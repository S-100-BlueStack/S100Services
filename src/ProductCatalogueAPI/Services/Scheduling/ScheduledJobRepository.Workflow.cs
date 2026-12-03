using System.Diagnostics;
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
        if (await GetAsync(jobId, token) is not { JobType: ScheduledJobType.PublishDataset } ||
            await CheckLeaseAsync(jobId, lease, sid, renew: false, token) is null)
            return false;

        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT CONVERT(varchar(64), a.sha256, 2), DATALENGTH(a.content), a.content
            FROM dbo.ProductDelivery d
            JOIN dbo.ProductArtifact a ON a.product_artifact_id = d.exchange_set_id AND a.product_revision_id = d.product_revision_id
            WHERE d.delivery_id = @DeliveryId AND d.job_id = @JobId AND d.status = 'Sending';
            """;
        command.Parameters.Add("@DeliveryId", SqlDbType.UniqueIdentifier).Value = deliveryId;
        command.Parameters.Add("@JobId", SqlDbType.UniqueIdentifier).Value = jobId;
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
        if (job?.JobType != ScheduledJobType.PublishDataset)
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
    internal async Task<Guid> EnqueueWorkflowAsync<T>(ScheduledJobType type, string key, T payload, CancellationToken token, Guid? packageId = null) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var id = await EnqueueWorkflowAsync(db, tx, type, key, payload, token, packageId);
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    internal async Task<Guid> EnqueueWorkflowAsync<T>(SqlConnection db, SqlTransaction tx, ScheduledJobType type, string key, T payload, CancellationToken token, Guid? packageId = null, Guid? revisionId = null, Guid? relatedRevisionId = null) {
        var existingId = await FindActiveWorkflowAsync(db, tx, type, key, token);
        return existingId ?? await InsertWorkflowAsync(db, tx, type, key, payload, null, token, packageId, revisionId, relatedRevisionId);
    }

    /// <summary>Locks admission for the work key so the caller can decide whether to reuse the active job.</summary>
    private static Task<Guid?> FindActiveWorkflowAsync(SqlConnection db, SqlTransaction tx, ScheduledJobType type, string key, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT job_id FROM dbo.Job WITH (UPDLOCK, HOLDLOCK, INDEX(UX_Job_ActiveWork))
            WHERE job_type = @Type AND work_key = @Key AND work_key IS NOT NULL AND finished_at_utc IS NULL;
            """, new { Type = (int)type, Key = key }, tx, cancellationToken: token));

    /// <summary>Inserts a job and its request identity in the transaction that owns admission.</summary>
    private async Task<Guid> InsertWorkflowAsync<T>(SqlConnection db, SqlTransaction tx, ScheduledJobType type, string key, T payload, Guid? requestId, CancellationToken token, Guid? packageId = null, Guid? revisionId = null, Guid? relatedRevisionId = null) {
        var id = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            DECLARE @Now datetimeoffset(7) = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            INSERT dbo.Job(job_id, operation_id, job_type, state, created_at_utc, available_at_utc,
                scan_through_utc, attempt, max_attempts, work_key, payload, enqueue_request_id, package_id, revision_id, related_revision_id)
            VALUES (@Id, @Operation, @Type, 0, @Now, @Now, @Now, 0, @Attempts, @Key, @Payload, @RequestId, @PackageId, @RevisionId, @RelatedRevisionId);
            """, new { Id = id, Operation = Guid.NewGuid(), Type = (int)type, Key = key, Payload = payload is null ? null : JsonSerializer.Serialize(payload), RequestId = requestId, PackageId = packageId, RevisionId = revisionId, RelatedRevisionId = relatedRevisionId,
                Attempts = type == ScheduledJobType.PublishDataset ? 1 : options.Value.MaxAttempts },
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
        var started = Stopwatch.GetTimestamp();
        var stage = "OpenSystemDatabase";
        try {
            await using var db = (SqlConnection)connections.Create();
            await db.OpenAsync(token);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
            const ScheduledJobType type = ScheduledJobType.ExportDataset;
            stage = "CheckIdempotency";
            if (requestId.HasValue) {
                var previous = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
                    SELECT job_id FROM dbo.Job WITH (UPDLOCK, HOLDLOCK)
                    WHERE job_type = @Type AND work_key = @Source AND enqueue_request_id = @RequestId;
                    """, new { Type = (int)type, Source = source, RequestId = requestId.Value }, tx, cancellationToken: token));
                if (previous.HasValue)
                    return previous.Value;
            }

            stage = "PrepareCatalogueAndWorkflow";
            var prepareStarted = Stopwatch.GetTimestamp();
            var work = await prepare(db, tx);
            logger.LogInformation("ENC export admission preparation ended. DatasetName: {DatasetName}. PrepareMs: {PrepareMs:F1}.", source, Stopwatch.GetElapsedTime(prepareStarted).TotalMilliseconds);
            if (work is null)
                return null;
            stage = "CheckActiveWork";
            var active = await FindActiveWorkflowAsync(db, tx, type, source, token);
            // A distinct source event may be newer than the active snapshot's fixed archive cutoff.
            if (active.HasValue)
                return requestId.HasValue ? null : active.Value;
            stage = "InsertJob";
            var id = await InsertWorkflowAsync(db, tx, type, source, work, requestId, token);
            stage = "Commit";
            await tx.CommitAsync(CancellationToken.None);
            stage = "Committed";
            return id;
        }
        finally {
            logger.LogInformation("ENC export admission ended. DatasetName: {DatasetName}. Stage: {Stage}. TotalMs: {TotalMs:F1}. RequestCancelled: {RequestCancelled}.",
                source, stage, Stopwatch.GetElapsedTime(started).TotalMilliseconds, token.IsCancellationRequested);
        }
    }

    /// <summary>Coalesces Scheduler scan ticks and allows a timed-out enqueue to be replayed.</summary>
    internal async Task<Guid> EnqueueDetectionAsync(Guid requestId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        const string key = "recurrence";
        const ScheduledJobType type = ScheduledJobType.DetectENCChanges;
        var active = await FindActiveWorkflowAsync(db, tx, type, key, token);
        var previous = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT job_id FROM dbo.Job WITH (UPDLOCK, HOLDLOCK)
            WHERE job_type = @Type AND work_key = @Key AND enqueue_request_id = @RequestId;
            """, new { Type = (int)type, Key = key, RequestId = requestId }, tx, cancellationToken: token));
        var id = previous ?? active ?? await InsertWorkflowAsync<object?>(db, tx, type, key, null, requestId, token);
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
            SELECT payload FROM dbo.Job WHERE job_id = @Id;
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

        var previous = await ReadCompletionAsync(db, tx, lease.LeaseId, token);
        if (previous is not null)
            return previous.Matches(resultHash) ? new(ScheduledJobState.Succeeded) : null;
        if (!job.CanUse(lease, await UtcNowAsync(db, tx, token)))
            return null;
        var payload = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT payload FROM dbo.Job WHERE job_id = @Id;
            """, new { Id = id }, tx, cancellationToken: token));
        if (!await apply(db, tx, payload))
            return null;
        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;
        await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Succeeded, CompletedReceipt, null, token, resultHash);
        await tx.CommitAsync(CancellationToken.None);
        return new(ScheduledJobState.Succeeded);
    }
}
