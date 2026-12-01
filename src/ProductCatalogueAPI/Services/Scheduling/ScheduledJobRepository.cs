using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Commits queue ownership, attempt receipts and bathymetric scan progress in the System database.</summary>
/// <param name="connections">Factory for connections to the API-owned System database.</param>
/// <param name="options">Lease, recurrence and retry policy.</param>
public sealed partial class ScheduledJobRepository(DbConnectionFactory connections, IOptions<ScheduledJobOptions> options)
{
    internal const string BathymetricCheckpointKey = "DetectBathymetricSurfaceChangesJob";

    private const int CompletedReceipt = 1;
    private const int FailedReceipt = 2;
    private const int ExpiredReceipt = 3;
    private const string Columns = """
        j.job_id AS JobId, j.operation_id AS OperationId, j.job_type AS JobType, j.state AS State,
        j.created_at_utc AS CreatedAtUtc, j.available_at_utc AS AvailableAtUtc, j.finished_at_utc AS FinishedAtUtc,
        j.attempt AS Attempt, j.max_attempts AS MaxAttempts, j.cancellation_requested AS CancellationRequested,
        j.last_failure AS LastFailure, j.scan_after_utc AS ScanAfterUtc, j.scan_through_utc AS ScanThroughUtc,
        j.lease_id AS LeaseId, j.lease_expires_at_utc AS LeaseExpiresAtUtc
        """;

    /// <summary>Lists recent jobs and optionally restricts the result to queued or leased work.</summary>
    /// <param name="activeOnly">Whether to exclude terminal jobs.</param>
    /// <param name="token">Cancels the SQL read.</param>
    /// <param name="packageId">Optional exact ENC package whose member jobs should be returned.</param>
    /// <returns>Up to 100 jobs with the newest first.</returns>
    public async Task<IReadOnlyList<ScheduledJobStatus>> ListAsync(bool activeOnly, CancellationToken token, Guid? packageId = null) {
        await using var db = (SqlConnection)connections.Create();
        var rows = await db.QueryAsync<JobRow>(new CommandDefinition($"""
            SELECT TOP (100) {Columns} FROM dbo.ScheduledJob j
            WHERE (@ActiveOnly = 0 OR j.finished_at_utc IS NULL)
              AND (@PackageId IS NULL OR EXISTS (SELECT 1 FROM dbo.ScheduledEncMember m
                  WHERE m.package_id = @PackageId AND (m.export_job_id = j.job_id OR m.validation_job_id = j.job_id)))
            ORDER BY j.created_at_utc DESC, j.job_id DESC;
            """, new { ActiveOnly = activeOnly, PackageId = packageId }, cancellationToken: token));
        return rows.Select(row => row.Status()).ToArray();
    }

    /// <summary>Reads queue status without exposing the current lease or worker identity.</summary>
    /// <param name="jobId">Identifier returned by the API.</param>
    /// <param name="token">Cancels the SQL read.</param>
    /// <returns>The job, or null when the job does not exist.</returns>
    public async Task<ScheduledJobStatus?> GetAsync(Guid jobId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        var row = await db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
            SELECT {Columns} FROM dbo.ScheduledJob j WHERE j.job_id = @JobId;
            """, new { JobId = jobId }, cancellationToken: token));
        return row?.Status();
    }

    /// <summary>Coalesces a due scan and leases at most one execution to the requesting identity.</summary>
    /// <param name="request">One free slot and its replayable claim identifier.</param>
    /// <param name="workerSid">Authenticated Windows SID obtained by the API.</param>
    /// <param name="token">Cancels the transaction before commit.</param>
    /// <returns>The current lease for this claim, or null if no assignable work exists.</returns>
    public async Task<ClaimedJob?> ClaimAsync(ClaimJobRequest request, string workerSid, CancellationToken token) {
        if (!Enum.IsDefined(request.Capability))
            throw new ArgumentOutOfRangeException(nameof(request));
        var scan = request.Capability == ScheduledJobType.DetectBathymetricChanges;
        var mailbox = request.Capability == ScheduledJobType.PollValidationMailbox;
        var maintenance = IsMaintenanceJob(request.Capability);
        var recurring = scan || mailbox || maintenance;

        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);

        // Only claimers materialize new ticks. Serialize that decision while allowing other
        // APIs to lock an existing job independently. The unique active-type index is a second guard.
        var claimedLock = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            DECLARE @Result int;
            EXEC @Result = sys.sp_getapplock @Resource = @Resource,
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
            SELECT @Result;
            """, new { Resource = $"ProductCatalogue:Schedule:{request.Capability}" }, tx, cancellationToken: token));
        if (claimedLock < 0)
            throw new TimeoutException("The scheduler could not acquire the recurrence transaction lock.");

        var parameters = new { JobType = (int)request.Capability, WorkerSid = workerSid, request.InstanceId, request.RequestId, Recurring = recurring };
        var priorClaim = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT lease_id FROM dbo.ScheduledJobAttempt
            WHERE worker_sid = @WorkerSid AND instance_id = @InstanceId AND request_id = @RequestId;
            """, parameters, tx, cancellationToken: token));
        if (priorClaim.HasValue) {
            var prior = await db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
                SELECT {Columns} FROM dbo.ScheduledJob j WITH (UPDLOCK)
                WHERE j.lease_id = @LeaseId AND j.job_type = @JobType;
                """, new { LeaseId = priorClaim, parameters.JobType }, tx, cancellationToken: token));
            var observedAt = await UtcNowAsync(db, tx, token);
            return prior is { CancellationRequested: false } && prior.LeaseExpiresAtUtc > observedAt
                ? await ClaimContractAsync(db, tx, prior, request.InstanceId, observedAt, token) : null;
        }

        var job = await db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
            SELECT TOP (1) {Columns} FROM dbo.ScheduledJob j WITH (UPDLOCK)
            WHERE j.job_type = @JobType AND j.finished_at_utc IS NULL
              AND (@Recurring = 1 OR j.state = 0 OR j.lease_expires_at_utc <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
            ORDER BY CASE WHEN j.state = 1 THEN 0 ELSE 1 END, j.available_at_utc, j.created_at_utc, j.job_id;
            """, parameters, tx, cancellationToken: token));
        var now = await UtcNowAsync(db, tx, token);

        if (job is not null && job.LeaseExpiresAtUtc <= now) {
            var nextState = job.CancellationRequested ? ScheduledJobState.Cancelled
                : job.Attempt >= job.MaxAttempts ? ScheduledJobState.Failed : ScheduledJobState.Pending;
            await ResolveAttemptAsync(db, tx, job, now, nextState, ExpiredReceipt, JobFailureCode.LeaseExpired, token);
            await tx.CommitAsync(CancellationToken.None);
            return null;
        }

        if (scan && !options.Value.BathymetricDetectionEnabled || mailbox && !options.Value.MailboxExecutionEnabled ||
            maintenance && !options.Value.MaintenanceExecutionEnabled)
            return null;
        if (job is null && recurring)
            job = await MaterializeAsync(db, tx, request.Capability, now, token);
        if (job is null || job.State != ScheduledJobState.Pending || job.AvailableAtUtc > now)
            return null;

        var encPlan = recurring ? null : await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token);
        if (!recurring && encPlan is null) {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ScheduledJob SET state = 5, finished_at_utc = @Now WHERE job_id = @JobId;
                """, new { job.JobId, Now = now }, tx, cancellationToken: token));
            await tx.CommitAsync(CancellationToken.None);
            return null;
        }

        var leaseId = Guid.NewGuid();
        var expires = now.AddSeconds(options.Value.LeaseSeconds);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ScheduledJob
            SET state = 1, attempt = attempt + 1, lease_id = @LeaseId, lease_expires_at_utc = @Expires
            WHERE job_id = @JobId;
            INSERT dbo.ScheduledJobAttempt(lease_id, job_id, instance_id, request_id, worker_sid, claimed_at_utc)
            VALUES (@LeaseId, @JobId, @InstanceId, @RequestId, @WorkerSid, @Now);
            """, new { job.JobId, LeaseId = leaseId, Expires = expires, request.InstanceId, request.RequestId, WorkerSid = workerSid, Now = now },
            tx, cancellationToken: token));
        await tx.CommitAsync(CancellationToken.None);
        return new ClaimedJob(job.JobId, job.JobType, new JobLease(request.InstanceId, job.OperationId, leaseId),
            expires - now, job.Attempt + 1, scan ? job.ScanPlan() : null) { EncMember = encPlan?.Plan() };
    }

    /// <summary>Verifies the exact execution lease and optionally renews it.</summary>
    /// <param name="jobId">Queue job being executed.</param>
    /// <param name="lease">Operation and attempt issued to this worker.</param>
    /// <param name="workerSid">Authenticated Windows SID obtained by the API.</param>
    /// <param name="renew">Whether to extend the lease from SQL Server's current UTC time.</param>
    /// <param name="token">Cancels the database operation.</param>
    /// <returns>Lease status, or null for a cancelled, expired or unowned attempt.</returns>
    public async Task<JobLeaseStatus?> CheckLeaseAsync(Guid jobId, JobLease lease, string workerSid, bool renew, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);

        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || !await OwnsAttemptAsync(db, tx, job, lease, workerSid, token))
            return null;
        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now) || IsEncJob(job.JobType) &&
            await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token) is null)
            return null;

        var expires = job.LeaseExpiresAtUtc!.Value;
        if (renew) {
            var proposed = now.AddSeconds(options.Value.LeaseSeconds);
            if (proposed > expires) {
                expires = proposed;
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.ScheduledJob SET lease_expires_at_utc = @Expires WHERE job_id = @JobId;
                    """, new { Expires = expires, JobId = jobId }, tx, cancellationToken: token));
            }
        }
        await tx.CommitAsync(CancellationToken.None);
        return new JobLeaseStatus(expires - now);
    }

    /// <summary>Records an explicit empty scan under the exact execution that observed it.</summary>
    internal async Task<bool> RecordEmptyScanAsync(Guid jobId, JobLease lease, string workerSid, BathymetricScanPlan scan, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || job.JobType != ScheduledJobType.DetectBathymetricChanges || job.ScanPlan() != scan ||
            !await OwnsAttemptAsync(db, tx, job, lease, workerSid, token))
            return false;
        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return false;

        await db.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ScheduledJobEmptyScan(lease_id, recorded_at_utc)
            SELECT @LeaseId, @Now WHERE NOT EXISTS (SELECT 1 FROM dbo.ScheduledJobEmptyScan WHERE lease_id = @LeaseId);
            """, new { lease.LeaseId, Now = now }, tx, cancellationToken: token));
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    /// <summary>Commits a valid execution receipt and any associated checkpoint in a single transaction.</summary>
    /// <param name="jobId">Queue job being executed.</param>
    /// <param name="lease">Identity issued to this attempt.</param>
    /// <param name="workerSid">Authenticated Windows SID obtained by the API.</param>
    /// <param name="completedScan">The complete scan window on success.</param>
    /// <param name="failure">Execution failure on an unsuccessful run.</param>
    /// <param name="token">Cancels the database operation before commit.</param>
    /// <returns>Original receipt outcome, or null for a stale or conflicting submission.</returns>
    public async Task<JobReceipt?> SubmitAsync(Guid jobId, JobLease lease, string workerSid, BathymetricScanPlan? completedScan, JobFailureCode? failure, CancellationToken token) {
        if ((completedScan is null) == (failure is null))
            throw new ArgumentException("Supply exactly one scan result or failure code.");

        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);

        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || job.OperationId != lease.OperationId ||
            completedScan is not null && job.JobType != ScheduledJobType.DetectBathymetricChanges)
            return null;

        var receiptKind = failure.HasValue ? FailedReceipt : CompletedReceipt;
        var attempt = await db.QuerySingleOrDefaultAsync<AttemptRow>(new CommandDefinition("""
            SELECT receipt_kind AS Kind, receipt_state AS State, receipt_failure AS Failure
            FROM dbo.ScheduledJobAttempt
            WHERE lease_id = @LeaseId AND job_id = @JobId AND instance_id = @InstanceId AND worker_sid = @WorkerSid;
            """, new { JobId = jobId, lease.LeaseId, lease.InstanceId, WorkerSid = workerSid }, tx, cancellationToken: token));
        if (attempt is null || completedScan is not null && completedScan != job.ScanPlan())
            return null;
        if (attempt.Kind.HasValue)
            return attempt.Kind == receiptKind && attempt.Failure == failure ? new JobReceipt(attempt.State!.Value) : null;

        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;

        ScheduledJobState next;
        if (failure.HasValue) {
            next = job.Attempt >= job.MaxAttempts || failure == JobFailureCode.ExecutionNotImplemented
                ? ScheduledJobState.Failed : ScheduledJobState.Pending;
        }
        else {
            // An acknowledged UTC range is not evidence that the worker accounted for the source.
            var accounted = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT COUNT(*) FROM dbo.ScheduledJobEmptyScan WHERE lease_id = @LeaseId;
                """, new { lease.LeaseId }, tx, cancellationToken: token));
            if (accounted != 1)
                return null;

            // Validate the persisted checkpoint under a range lock and commit its update with the receipt.
            // If another writer advanced it, this scan cannot consume a different source window.
            var stored = await ReadCheckpointAsync(db, tx, token);
            next = stored == job.ScanAfterUtc ? ScheduledJobState.Succeeded : ScheduledJobState.Superseded;
            if (next == ScheduledJobState.Succeeded) {
                // Copy the stored cutoff in SQL to avoid datetime parameter rounding.
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT dbo.JobRunState(job_name, last_successful_run_utc)
                    SELECT @CheckpointKey, CONVERT(datetime2(7), scan_through_utc)
                    FROM dbo.ScheduledJob WHERE job_id = @JobId;
                    """, new { CheckpointKey = BathymetricCheckpointKey, job.JobId },
                    tx, cancellationToken: token));
            }
        }
        await ResolveAttemptAsync(db, tx, job, now, next, receiptKind, failure, token);
        await tx.CommitAsync(CancellationToken.None);
        return new JobReceipt(next);
    }

    /// <summary>Stops a job from accepting further claims or results.</summary>
    /// <param name="jobId">Job to cancel.</param>
    /// <param name="token">Cancels the database operation.</param>
    /// <returns>Whether a queued or leased job was found.</returns>
    public async Task<bool> CancelAsync(Guid jobId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || job.State is not (ScheduledJobState.Pending or ScheduledJobState.Running))
            return false;

        var now = await UtcNowAsync(db, tx, token);
        if (job.State == ScheduledJobState.Running && job.LeaseExpiresAtUtc <= now) {
            await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Cancelled, ExpiredReceipt, JobFailureCode.LeaseExpired, token);
            await tx.CommitAsync(CancellationToken.None);
            return true;
        }

        if (job.State == ScheduledJobState.Pending && IsEncJob(job.JobType)) {
            var member = await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token);
            if (member is not null)
                await SetEncStateAsync(db, tx, member, ProductState.Error, "ENC_SCHEDULED_ATTEMPT_ENDED", token);
        }
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ScheduledJob
            SET cancellation_requested = 1,
                state = CASE WHEN state = 0 THEN 4 ELSE state END,
                finished_at_utc = CASE WHEN state = 0 THEN TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00') ELSE finished_at_utc END
            WHERE job_id = @JobId;
            """, new { JobId = jobId }, tx, cancellationToken: token));
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    private static Task<JobRow?> LockJobAsync(SqlConnection db, SqlTransaction tx, Guid jobId, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
            SELECT {Columns} FROM dbo.ScheduledJob j WITH (UPDLOCK) WHERE j.job_id = @JobId;
            """, new { JobId = jobId }, tx, cancellationToken: token));

    private static Task<bool> OwnsAttemptAsync(SqlConnection db, SqlTransaction tx, JobRow job, JobLease lease, string workerSid, CancellationToken token) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM dbo.ScheduledJobAttempt WHERE lease_id = @LeaseId AND job_id = @JobId
                AND instance_id = @InstanceId AND worker_sid = @WorkerSid
            ) THEN 1 ELSE 0 END);
            """, new { job.JobId, lease.LeaseId, lease.InstanceId, WorkerSid = workerSid }, tx, cancellationToken: token));

    private static Task<DateTimeOffset> UtcNowAsync(SqlConnection db, SqlTransaction tx, CancellationToken token) =>
        db.ExecuteScalarAsync<DateTimeOffset>(new CommandDefinition("""
            SELECT TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            """, transaction: tx, cancellationToken: token));

    private static Task<DateTimeOffset?> ReadCheckpointAsync(SqlConnection db, SqlTransaction tx, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<DateTimeOffset?>(new CommandDefinition("""
            SELECT TOP (1) TODATETIMEOFFSET(last_successful_run_utc, '+00:00')
            FROM dbo.JobRunState WITH (UPDLOCK, HOLDLOCK, INDEX(IX_JobRunState_JobNameId))
            WHERE job_name = @CheckpointKey ORDER BY id DESC;
            """, new { CheckpointKey = BathymetricCheckpointKey }, tx, cancellationToken: token));

    private async Task<JobRow?> MaterializeAsync(SqlConnection db, SqlTransaction tx, ScheduledJobType type, DateTimeOffset now, CancellationToken token) {
        var last = await db.QuerySingleOrDefaultAsync<LatestScan>(new CommandDefinition("""
            SELECT TOP (1) created_at_utc AS CreatedAtUtc, last_failure AS LastFailure
            FROM dbo.ScheduledJob WHERE job_type = @JobType ORDER BY created_at_utc DESC, job_id DESC;
            """, new { JobType = (int)type }, tx, cancellationToken: token));
        var bathymetry = type == ScheduledJobType.DetectBathymetricChanges;
        var interval = bathymetry ? options.Value.BathymetricIntervalSeconds : 60;
        var due = type == ScheduledJobType.ReconcileProductHistory
            ? last is null || last.CreatedAtUtc.UtcTicks / TimeSpan.FromMinutes(15).Ticks < now.UtcTicks / TimeSpan.FromMinutes(15).Ticks
            : last is null || last.CreatedAtUtc.AddSeconds(interval) <= now;
        // A permanent implementation failure stops this recurrence pending an operator review.
        if (last?.LastFailure == JobFailureCode.ExecutionNotImplemented || !due)
            return null;

        var after = bathymetry ? await ReadCheckpointAsync(db, tx, token) : null;
        if (after >= now)
            return null;
        var job = new JobRow {
            JobId = Guid.NewGuid(), OperationId = Guid.NewGuid(), JobType = type, State = ScheduledJobState.Pending,
            CreatedAtUtc = now, AvailableAtUtc = now, ScanAfterUtc = after, ScanThroughUtc = now, MaxAttempts = options.Value.MaxAttempts
        };
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ScheduledJob(job_id, operation_id, job_type, state, created_at_utc, available_at_utc,
                scan_after_utc, scan_through_utc, attempt, max_attempts)
            VALUES (@JobId, @OperationId, @JobType, @State, @CreatedAtUtc, @AvailableAtUtc,
                @ScanAfterUtc, @ScanThroughUtc, @Attempt, @MaxAttempts);
            """, job, tx, cancellationToken: token));
        return job;
    }

    private async Task ResolveAttemptAsync(SqlConnection db, SqlTransaction tx, JobRow job, DateTimeOffset now, ScheduledJobState next,
        int receiptKind, JobFailureCode? failure, CancellationToken token) {
        if (IsEncJob(job.JobType) &&
            (next is ScheduledJobState.Failed or ScheduledJobState.Cancelled)) {
            var member = await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token);
            if (member is not null)
                await SetEncStateAsync(db, tx, member, ProductState.Error, "ENC_SCHEDULED_ATTEMPT_ENDED", token);
        }

        var retry = next == ScheduledJobState.Pending;
        var seconds = Math.Min(options.Value.RetryLimitSeconds, 5 * Math.Pow(2, job.Attempt - 1));
        var available = retry ? now.AddSeconds(seconds) : job.AvailableAtUtc;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ScheduledJobAttempt
            SET receipt_kind = @ReceiptKind, receipt_state = @State, receipt_failure = @Failure, received_at_utc = @Now
            WHERE lease_id = @LeaseId;
            UPDATE dbo.ScheduledJob
            SET state = @State, available_at_utc = @Available, finished_at_utc = @Finished,
                lease_id = NULL, lease_expires_at_utc = NULL, last_failure = @Failure
            WHERE job_id = @JobId;
            """, new { job.JobId, job.LeaseId, ReceiptKind = receiptKind, State = (int)next, Failure = (int?)failure, Now = now,
                Available = available, Finished = retry ? (DateTimeOffset?)null : now }, tx, cancellationToken: token));
    }

    private static bool IsEncJob(ScheduledJobType type) => type is ScheduledJobType.ExportEncMember or ScheduledJobType.ValidateEncMember;

    internal static bool IsMaintenanceJob(ScheduledJobType type) =>
        type is ScheduledJobType.ReconcileProductHistory or ScheduledJobType.ReconcileAcceptedPackages;

    private sealed record LatestScan(DateTimeOffset CreatedAtUtc, JobFailureCode? LastFailure);

    private sealed class JobRow
    {
        public Guid JobId { get; init; }
        public Guid OperationId { get; init; }
        public ScheduledJobType JobType { get; init; }
        public ScheduledJobState State { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset AvailableAtUtc { get; init; }
        public DateTimeOffset? FinishedAtUtc { get; init; }
        public DateTimeOffset? ScanAfterUtc { get; init; }
        public DateTimeOffset ScanThroughUtc { get; init; }
        public int Attempt { get; init; }
        public int MaxAttempts { get; init; }
        public bool CancellationRequested { get; init; }
        public JobFailureCode? LastFailure { get; init; }
        public Guid? LeaseId { get; init; }
        public DateTimeOffset? LeaseExpiresAtUtc { get; init; }

        public BathymetricScanPlan ScanPlan() => new(ScanAfterUtc, ScanThroughUtc);

        public bool CanUse(JobLease lease, DateTimeOffset now) =>
            State == ScheduledJobState.Running && !CancellationRequested && OperationId == lease.OperationId
            && LeaseId == lease.LeaseId && LeaseExpiresAtUtc > now;

        public ClaimedJob Claim(Guid instanceId, DateTimeOffset now) =>
            new(JobId, JobType, new JobLease(instanceId, OperationId, LeaseId!.Value), LeaseExpiresAtUtc!.Value - now, Attempt,
                JobType == ScheduledJobType.DetectBathymetricChanges ? ScanPlan() : null);

        public ScheduledJobStatus Status() =>
            new(JobId, OperationId, JobType, State, CreatedAtUtc, AvailableAtUtc, FinishedAtUtc, Attempt, MaxAttempts, CancellationRequested, LastFailure);
    }

    private sealed class AttemptRow
    {
        public int? Kind { get; init; }
        public ScheduledJobState? State { get; init; }
        public JobFailureCode? Failure { get; init; }
    }
}
