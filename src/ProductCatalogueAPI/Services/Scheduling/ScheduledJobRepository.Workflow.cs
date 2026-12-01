using System.Text.Json;
using System.Security.Cryptography;
using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Detection;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    /// <summary>Streams only the immutable payload named by the current prepared publication attempt.</summary>
    internal async Task<bool> StreamPublicationAsync(Guid jobId, JobLease lease, string sid, Guid deliveryId,
        Func<Stream, string, long, CancellationToken, Task> write, CancellationToken token) {
        if (await GetAsync(jobId, token) is not { JobType: ScheduledJobType.PublishProduct } ||
            await CheckLeaseAsync(jobId, lease, sid, renew: false, token) is null)
            return false;

        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT CONVERT(varchar(64), a.sha256, 2), DATALENGTH(a.content), a.content
            FROM dbo.ProductIcEncDelivery d
            CROSS APPLY (SELECT TOP (1) a.content, a.sha256 FROM dbo.ProductArtifact a
                WHERE a.product_revision_id = d.product_revision_id AND a.product_export_track_id = d.product_export_track_id
                    AND a.artifact_kind = 'ExchangeSet' ORDER BY a.created_at_utc DESC, a.product_artifact_id DESC) a
            WHERE d.delivery_id = @DeliveryId AND d.job_id = @JobId AND d.status = 'Sending' AND d.is_simulation = 0;
            """;
        command.Parameters.Add("@DeliveryId", SqlDbType.UniqueIdentifier).Value = deliveryId;
        command.Parameters.Add("@JobId", SqlDbType.NVarChar, 100).Value = jobId.ToString("D");
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleRow, token);
        if (!await reader.ReadAsync(token))
            return false;
        var hash = reader.GetString(0);
        var length = reader.GetInt64(1);
        await using var stream = reader.GetStream(2);
        await write(stream, hash, length, token);
        return true;
    }

    /// <summary>Closes an expired publication attempt without releasing a possibly transmitted delivery.</summary>
    internal async Task<bool> IsTerminalPublicationAsync(Guid id, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, id, token);
        if (job?.JobType != ScheduledJobType.PublishProduct)
            return false;
        if (job.FinishedAtUtc.HasValue)
            return true;
        var now = await UtcNowAsync(db, tx, token);
        if (job.State != ScheduledJobState.Running || job.LeaseExpiresAtUtc > now)
            return false;
        await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Failed, ExpiredReceipt, JobFailureCode.LeaseExpired, token);
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    /// <summary>Queues an API-owned, typed command, coalescing active requests for the same exact identity.</summary>
    internal async Task<Guid> EnqueueWorkflowAsync<T>(ScheduledJobType type, string key, T payload, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var id = await EnqueueWorkflowAsync(db, tx, type, key, payload, token);
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    internal async Task<Guid> EnqueueWorkflowAsync<T>(SqlConnection db, SqlTransaction tx, ScheduledJobType type, string key, T payload, CancellationToken token) {
        var existingId = await FindActiveWorkflowAsync(db, tx, type, key, token);
        return existingId ?? await InsertWorkflowAsync(db, tx, type, key, payload, null, token);
    }

    /// <summary>Locks admission for the work key so the caller can decide whether to reuse the active job.</summary>
    private static Task<Guid?> FindActiveWorkflowAsync(SqlConnection db, SqlTransaction tx, ScheduledJobType type, string key, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT j.job_id FROM dbo.ScheduledWorkflow w WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.ScheduledJob j ON j.job_id = w.job_id
            WHERE w.job_type = @Type AND w.work_key = @Key AND j.finished_at_utc IS NULL;
            """, new { Type = (int)type, Key = key }, tx, cancellationToken: token));

    /// <summary>Inserts a job and its request identity in the transaction that owns admission.</summary>
    private async Task<Guid> InsertWorkflowAsync<T>(SqlConnection db, SqlTransaction tx, ScheduledJobType type, string key, T payload, Guid? requestId, CancellationToken token) {
        var id = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            DECLARE @Now datetimeoffset(7) = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            INSERT dbo.ScheduledJob(job_id, operation_id, job_type, state, created_at_utc, available_at_utc, scan_through_utc, attempt, max_attempts)
            VALUES (@Id, @Operation, @Type, 0, @Now, @Now, @Now, 0, @Attempts);
            INSERT dbo.ScheduledWorkflow(job_id, job_type, work_key, payload, request_id) VALUES (@Id, @Type, @Key, @Payload, @RequestId);
            """, new { Id = id, Operation = Guid.NewGuid(), Type = (int)type, Key = key, Payload = JsonSerializer.Serialize(payload), RequestId = requestId,
                Attempts = type == ScheduledJobType.PublishProduct ? 1 : options.Value.MaxAttempts },
            tx, cancellationToken: token));
        return id;
    }

    /// <summary>Resolves a previous trigger or reserves one snapshot after checking the exact pair's eligibility.</summary>
    /// <param name="source">Canonical S-101 dataset name.</param>
    /// <param name="token">Cancels the SQL read or admission before commit.</param>
    /// <param name="prepare">Checks catalogue and workflow state and sets the source window in the admission transaction.</param>
    /// <param name="requestId">Optional durable event identity scoped to the source dataset.</param>
    /// <returns>The exact job ID, or null if the package is unavailable or another trigger is active.</returns>
    internal async Task<Guid?> QueueEncSnapshotAsync(string source, CancellationToken token,
        Func<SqlConnection, SqlTransaction, Task<ScheduledEncWorkflow.SnapshotWork?>> prepare, Guid? requestId = null) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        const ScheduledJobType type = ScheduledJobType.BuildEncSnapshot;
        if (requestId.HasValue) {
            var previous = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
                SELECT job_id FROM dbo.ScheduledWorkflow WITH (UPDLOCK, HOLDLOCK)
                WHERE job_type = @Type AND work_key = @Source AND request_id = @RequestId;
                """, new { Type = (int)type, Source = source, RequestId = requestId.Value }, tx, cancellationToken: token));
            if (previous.HasValue)
                return previous.Value;
        }

        var work = await prepare(db, tx);
        if (work is null)
            return null;
        var active = await FindActiveWorkflowAsync(db, tx, type, source, token);
        // A distinct source event may be newer than the active snapshot's fixed archive cutoff.
        if (active.HasValue)
            return requestId.HasValue ? null : active.Value;
        var id = await InsertWorkflowAsync(db, tx, type, source, work, requestId, token);
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    /// <summary>Reads or mutates a command in the transaction that owns its current attempt.</summary>
    internal async Task<T?> UseWorkflowAsync<T>(Guid id, JobLease lease, string sid, ScheduledJobType type,
        Func<SqlConnection, SqlTransaction, string?, Task<T?>> apply, CancellationToken token) where T : class {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, id, token);
        if (job?.JobType != type || !await OwnsAttemptAsync(db, tx, job, lease, sid, token) ||
            !job.CanUse(lease, await UtcNowAsync(db, tx, token)))
            return null;

        var payload = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT payload FROM dbo.ScheduledWorkflow WHERE job_id = @Id;
            """, new { Id = id }, tx, cancellationToken: token));
        var result = await apply(db, tx, payload);
        if (result is null || !job.CanUse(lease, await UtcNowAsync(db, tx, token)))
            return null;
        await tx.CommitAsync(CancellationToken.None);
        return result;
    }

    /// <summary>Reads a command only for the executor owning its active lease.</summary>
    internal Task<T?> ReadWorkflowAsync<T>(Guid id, JobLease lease, string sid, ScheduledJobType type, CancellationToken token) where T : class =>
        UseWorkflowAsync<T>(id, lease, sid, type, (_, _, payload) => Task.FromResult(payload is null ? null : JsonSerializer.Deserialize<T>(payload)), token);

    /// <summary>Hashes the exact submitted result so a replay cannot substitute a different outcome.</summary>
    internal static byte[] HashWorkflowResult<T>(T result) {
        using var sha = SHA256.Create();
        using var hashStream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        JsonSerializer.Serialize(hashStream, result);
        hashStream.FlushFinalBlock();
        return sha.Hash!;
    }

    /// <summary>Completes an API command in the same transaction as its accepted domain result.</summary>
    internal async Task<JobReceipt?> CompleteWorkflowAsync(Guid id, JobLease lease, string sid, ScheduledJobType type,
        Func<SqlConnection, SqlTransaction, string?, Task<bool>> apply, CancellationToken token, byte[]? resultHash = null) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, id, token);
        if (job?.JobType != type || job.OperationId != lease.OperationId || !await OwnsAttemptAsync(db, tx, job, lease, sid, token))
            return null;

        var previous = await db.QuerySingleOrDefaultAsync<WorkflowReceipt>(new CommandDefinition("""
            SELECT r.result_sha256 AS Hash
            FROM dbo.ScheduledJobAttempt a LEFT JOIN dbo.ScheduledWorkflowReceipt r ON r.lease_id = a.lease_id
            WHERE a.lease_id = @LeaseId AND a.receipt_kind = 1 AND a.receipt_state = 2;
            """, new { lease.LeaseId }, tx, cancellationToken: token));
        if (previous is not null)
            return previous.Hash is null ? resultHash is null ? new(ScheduledJobState.Succeeded) : null
                : resultHash is not null && previous.Hash.AsSpan().SequenceEqual(resultHash) ? new(ScheduledJobState.Succeeded) : null;
        if (!job.CanUse(lease, await UtcNowAsync(db, tx, token)))
            return null;
        var payload = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT payload FROM dbo.ScheduledWorkflow WHERE job_id = @Id;
            """, new { Id = id }, tx, cancellationToken: token));
        if (!await apply(db, tx, payload))
            return null;
        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;
        if (resultHash is not null)
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.ScheduledWorkflowReceipt(lease_id, result_sha256) VALUES (@LeaseId, @Hash);
                """, new { lease.LeaseId, Hash = resultHash }, tx, cancellationToken: token));
        await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Succeeded, CompletedReceipt, null, token);
        await tx.CommitAsync(CancellationToken.None);
        return new(ScheduledJobState.Succeeded);
    }
    private sealed class WorkflowReceipt {
        public byte[]? Hash { get; init; }
    }
}
