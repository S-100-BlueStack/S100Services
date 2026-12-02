using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    internal async Task<MailboxExecutionPlan?> PrepareMailboxAsync(Guid jobId, JobLease lease, string workerSid, ValidationEmailOptions settings, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        if (!await CanWriteMailboxAsync(db, tx, jobId, lease, workerSid, token))
            return null;

        var now = await UtcNowAsync(db, tx, token);
        var key = settings.Mode == ValidationEmailMode.Live ? settings.MailboxKey() : null;
        var stamp = settings.ExecutionStamp();
        var attempt = await ReadMailboxAttemptAsync(db, tx, lease.LeaseId, token);
        if (attempt is not null && !string.Equals(attempt.Stamp, stamp, StringComparison.Ordinal))
            return null;

        MailboxState? state = null;
        if (key is not null) {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.IcEncMailboxSync(mailbox_key, initial_from_utc, next_poll_at_utc, updated_at_utc)
                SELECT @Key, @Initial, CONVERT(datetime2(7), @Now), CONVERT(datetime2(7), @Now)
                WHERE NOT EXISTS (SELECT 1 FROM dbo.IcEncMailboxSync WITH (UPDLOCK, HOLDLOCK) WHERE mailbox_key = @Key);
                """, new { Key = key, Initial = now.AddDays(-settings.InitialLookbackDays), Now = now }, tx, cancellationToken: token));
            state = await ReadMailboxStateAsync(db, tx, key, token);
        }

        var due = state is not null && state.NextPollAtUtc <= now.UtcDateTime;
        if (attempt is null)
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ScheduledJobAttempt SET execution_context = @Context WHERE lease_id = @LeaseId;
                """, new { lease.LeaseId, Context = JsonSerializer.Serialize(new MailboxAttempt(key, stamp, due)) }, tx, cancellationToken: token));
        await tx.CommitAsync(CancellationToken.None);
        return new(due && (attempt?.ReadGraph ?? true), stamp, state?.InitialFromUtc ?? now, state?.Cursor);
    }

    internal async Task<bool> BeginMailboxPageAsync(Guid jobId, BeginMailboxPage request, string workerSid, string stamp, CancellationToken token) {
        var declaration = Hash(JsonSerializer.Serialize(request));
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        if (!await CanWriteMailboxAsync(db, tx, jobId, request.Lease, workerSid, token))
            return false;
        var attempt = await ReadMailboxAttemptAsync(db, tx, request.Lease.LeaseId, token, stamp);
        if (attempt is not { ReadGraph: true, Key: not null })
            return false;
        if (await ReadMailboxPageAsync(db, tx, request.PageId, request.Lease.LeaseId, token) is { } existing)
            return existing.Declaration.AsSpan().SequenceEqual(declaration);

        var state = await ReadMailboxStateAsync(db, tx, attempt.Key, token);
        var now = await UtcNowAsync(db, tx, token);
        if (state.NextPollAtUtc > now.UtcDateTime || !string.Equals(state.Cursor, request.ExpectedCursor, StringComparison.Ordinal) ||
            await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT COUNT(*) FROM dbo.IcEncMailboxPage WHERE lease_id = @LeaseId AND committed_at_utc IS NULL;
                """, new { request.Lease.LeaseId }, tx, cancellationToken: token)) != 0)
            return false;

        await db.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.IcEncMailboxPage(page_id, lease_id, expected_cursor, next_cursor, complete, reset, declaration_sha256)
            VALUES (@PageId, @LeaseId, @ExpectedCursor, @NextCursor, @Complete, @Reset, @Declaration);
            """, new { request.PageId, request.Lease.LeaseId, request.ExpectedCursor, request.NextCursor,
                request.Complete, request.Reset, Declaration = declaration }, tx, cancellationToken: token));
        if (request.MessageIds.Length > 0) {
            var hashes = request.MessageIds.Select(id => new { request.PageId, Hash = Hash(id) });
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.IcEncMailboxPageMessage(page_id, transport_id_hash) VALUES (@PageId, @Hash);
                """, hashes, tx, cancellationToken: token));
        }
        if (!await CanWriteMailboxAsync(db, tx, jobId, request.Lease, workerSid, token))
            return false;
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    internal async Task<bool> RecordMailboxEvidenceAsync(Guid jobId, JobLease lease, Guid pageId, ValidationEmailMessage message,
        bool retain, string workerSid, string stamp, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        if (!await CanWriteMailboxAsync(db, tx, jobId, lease, workerSid, token))
            return false;
        var attempt = await ReadMailboxAttemptAsync(db, tx, lease.LeaseId, token, stamp);
        var page = await ReadMailboxPageAsync(db, tx, pageId, lease.LeaseId, token);
        if (attempt is not { ReadGraph: true, Key: not null } || page is null || page.Reset)
            return false;

        var parameters = new { PageId = pageId, Hash = Hash(message.Id) };
        var accounted = await db.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition("""
            SELECT accounted FROM dbo.IcEncMailboxPageMessage WITH (UPDLOCK, HOLDLOCK)
            WHERE page_id = @PageId AND transport_id_hash = @Hash;
            """, parameters, tx, cancellationToken: token));
        if (accounted is null || page.CommittedAtUtc.HasValue && accounted != true)
            return false;
        if (accounted.Value)
            return true;

        if (retain) {
            var now = await UtcNowAsync(db, tx, token);
            await ValidationEmailRepository.InsertEvidenceAsync(db, tx, attempt.Key, message, now.UtcDateTime, token);
        }
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.IcEncMailboxPageMessage SET accounted = 1 WHERE page_id = @PageId AND transport_id_hash = @Hash;
            """, parameters, tx, cancellationToken: token));
        if (!await CanWriteMailboxAsync(db, tx, jobId, lease, workerSid, token))
            return false;
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    internal async Task<bool> CommitMailboxPageAsync(Guid jobId, CommitMailboxPage request, string workerSid, ValidationEmailOptions settings, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        if (!await CanWriteMailboxAsync(db, tx, jobId, request.Lease, workerSid, token))
            return false;
        var attempt = await ReadMailboxAttemptAsync(db, tx, request.Lease.LeaseId, token, settings.ExecutionStamp());
        var page = await ReadMailboxPageAsync(db, tx, request.PageId, request.Lease.LeaseId, token);
        if (attempt is not { ReadGraph: true, Key: not null } || page is null)
            return false;
        if (page.CommittedAtUtc.HasValue)
            return true;

        var state = await ReadMailboxStateAsync(db, tx, attempt.Key, token);
        if (!string.Equals(state.Cursor, page.ExpectedCursor, StringComparison.Ordinal) ||
            await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT COUNT(*) FROM dbo.IcEncMailboxPageMessage WHERE page_id = @PageId AND accounted = 0;
                """, new { request.PageId }, tx, cancellationToken: token)) != 0)
            return false;

        var now = await UtcNowAsync(db, tx, token);
        var next = page.Complete || page.Reset ? now.AddMinutes(settings.PollIntervalMinutes) : now;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.IcEncMailboxSync SET cursor_url = @Cursor,
                updated_at_utc = CONVERT(datetime2(7), @Now), next_poll_at_utc = CONVERT(datetime2(7), @Next)
            WHERE mailbox_key = @Key;
            UPDATE dbo.IcEncMailboxPage SET committed_at_utc = @Now WHERE page_id = @PageId;
            """, new { attempt.Key, Cursor = page.NextCursor, request.PageId, Now = now, Next = next }, tx, cancellationToken: token));
        if (!await CanWriteMailboxAsync(db, tx, jobId, request.Lease, workerSid, token))
            return false;
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    internal async Task<JobReceipt?> CompleteMailboxAsync(Guid jobId, JobLease lease, string workerSid, string stamp, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, jobId, token);
        if (job?.JobType != ScheduledJobType.PollValidationMailbox || job.OperationId != lease.OperationId ||
            !await OwnsAttemptAsync(db, tx, job, lease, workerSid, token))
            return null;
        if (await ReadCompletionAsync(db, tx, lease.LeaseId, token) is not null)
            return new(ScheduledJobState.Succeeded);

        var now = await UtcNowAsync(db, tx, token);
        var attempt = await ReadMailboxAttemptAsync(db, tx, lease.LeaseId, token, stamp);
        if (attempt is null || !job.CanUse(lease, now))
            return null;
        var canComplete = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN
                NOT EXISTS (SELECT 1 FROM dbo.IcEncMailboxPage WHERE lease_id = @LeaseId AND committed_at_utc IS NULL)
                AND (@ReadGraph = 0 OR EXISTS (SELECT 1 FROM dbo.IcEncMailboxPage WHERE lease_id = @LeaseId AND committed_at_utc IS NOT NULL))
                THEN 1 ELSE 0 END);
            """, new { lease.LeaseId, attempt.ReadGraph }, tx, cancellationToken: token));
        if (!canComplete)
            return null;

        await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Succeeded, CompletedReceipt, null, token);
        await tx.CommitAsync(CancellationToken.None);
        return new(ScheduledJobState.Succeeded);
    }

    private static async Task<bool> CanWriteMailboxAsync(SqlConnection db, SqlTransaction tx, Guid jobId, JobLease lease, string workerSid, CancellationToken token) {
        var job = await LockJobAsync(db, tx, jobId, token);
        return job?.JobType == ScheduledJobType.PollValidationMailbox &&
            await OwnsAttemptAsync(db, tx, job, lease, workerSid, token) && job.CanUse(lease, await UtcNowAsync(db, tx, token));
    }

    /// <summary>Reads the polling plan pinned to this lease and verifies the configuration when supplied.</summary>
    /// <param name="db">Open System database connection.</param>
    /// <param name="tx">Transaction holding the polling job lock.</param>
    /// <param name="leaseId">Lease that owns the polling plan.</param>
    /// <param name="token">Cancels the plan lookup.</param>
    /// <param name="stamp">Optional expected configuration digest.</param>
    /// <returns>The pinned plan, or null when it has not been prepared or the configuration has changed.</returns>
    private static async Task<MailboxAttempt?> ReadMailboxAttemptAsync(SqlConnection db, SqlTransaction tx, Guid leaseId, CancellationToken token, string? stamp = null) {
        var context = await db.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT execution_context FROM dbo.ScheduledJobAttempt WHERE lease_id = @LeaseId;
            """, new { LeaseId = leaseId }, tx, cancellationToken: token));
        var attempt = context is null ? null : JsonSerializer.Deserialize<MailboxAttempt>(context);
        return stamp is null || string.Equals(attempt?.Stamp, stamp, StringComparison.Ordinal) ? attempt : null;
    }

    private static Task<MailboxPage?> ReadMailboxPageAsync(SqlConnection db, SqlTransaction tx, Guid pageId, Guid leaseId, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<MailboxPage>(new CommandDefinition("""
            SELECT expected_cursor AS ExpectedCursor, next_cursor AS NextCursor, complete AS Complete, reset AS Reset,
                declaration_sha256 AS Declaration, committed_at_utc AS CommittedAtUtc
            FROM dbo.IcEncMailboxPage WHERE page_id = @PageId AND lease_id = @LeaseId;
            """, new { PageId = pageId, LeaseId = leaseId }, tx, cancellationToken: token));

    private static Task<MailboxState> ReadMailboxStateAsync(SqlConnection db, SqlTransaction tx, string key, CancellationToken token) =>
        db.QuerySingleAsync<MailboxState>(new CommandDefinition("""
            SELECT initial_from_utc AS InitialFromUtc, cursor_url AS [Cursor], next_poll_at_utc AS NextPollAtUtc
            FROM dbo.IcEncMailboxSync WITH (UPDLOCK, HOLDLOCK) WHERE mailbox_key = @Key;
            """, new { Key = key }, tx, cancellationToken: token));

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    /// <summary>Freezes the mailbox identity, configuration and permission to read Graph for one attempt.</summary>
    /// <param name="Key">Mailbox identity, absent for retry-only execution.</param>
    /// <param name="Stamp">Digest of the settings used to issue this plan.</param>
    /// <param name="ReadGraph">Whether this lease may advance the live cursor.</param>
    private sealed record MailboxAttempt(string? Key, string Stamp, bool ReadGraph);
    private sealed record MailboxState(DateTimeOffset InitialFromUtc, string? Cursor, DateTime NextPollAtUtc);
    private sealed record MailboxPage(string? ExpectedCursor, string? NextCursor, bool Complete, bool Reset, byte[] Declaration, DateTimeOffset? CommittedAtUtc);
}
