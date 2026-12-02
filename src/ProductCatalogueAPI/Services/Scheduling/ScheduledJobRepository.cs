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
              AND (@PackageId IS NULL OR (j.package_id = @PackageId AND j.job_type IN (2, 3)))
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
    public Task<ClaimedJob?> ClaimAsync(ClaimJobRequest request, string workerSid, CancellationToken token) =>
        IsDetection(request.Capability) ? Task.FromResult<ClaimedJob?>(null) : ClaimCoreAsync(request, workerSid, token);

    /// <summary>Records an externally triggered detection attempt and reserves its checkpoint window.</summary>
    internal Task<ClaimedJob?> StartDetectionAsync(ClaimJobRequest request, string workerSid, CancellationToken token) =>
        IsDetection(request.Capability) ? ClaimCoreAsync(request, workerSid, token) : Task.FromResult<ClaimedJob?>(null);

    internal static bool IsDetection(ScheduledJobType type) =>
        type is ScheduledJobType.DetectEncChanges or ScheduledJobType.DetectBathymetricChanges;

    private async Task<ClaimedJob?> ClaimCoreAsync(ClaimJobRequest request, string workerSid, CancellationToken token) {
        if (!Enum.IsDefined(request.Capability))
            throw new ArgumentOutOfRangeException(nameof(request));
        var scan = request.Capability == ScheduledJobType.DetectBathymetricChanges;
        var mailbox = request.Capability == ScheduledJobType.PollValidationMailbox;
        var maintenance = IsMaintenanceJob(request.Capability);
        var automaticPublication = request.Capability == ScheduledJobType.SchedulePublication;
        var recurring = scan || mailbox || maintenance || automaticPublication || request.Capability == ScheduledJobType.DetectEncChanges;

        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);

        // Only claimers materialize new ticks. Serialize that decision while allowing other
        // APIs to lock an existing job independently. The unique active-work index is a second guard.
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
              AND (j.state <> 0 OR NOT EXISTS (
                 SELECT 1 FROM dbo.ProductRevision r
                 JOIN dbo.ProductExportTrackFreezeHold h ON h.product_export_track_id = r.product_export_track_id
                 WHERE r.product_revision_id = j.revision_id AND j.job_type IN (2, 3)))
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

        if (mailbox && !options.Value.MailboxExecutionEnabled || maintenance && !options.Value.MaintenanceExecutionEnabled ||
            automaticPublication && !options.Value.AutomaticSimulationPublicationEnabled)
            return null;
        if (job is null && recurring)
            job = await MaterializeAsync(db, tx, request.Capability, now, token);
        if (job is null || job.State != ScheduledJobState.Pending || job.AvailableAtUtc > now)
            return null;

        var encPlan = IsEncJob(job.JobType) ? await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token) : null;
        if (IsEncJob(job.JobType) && encPlan is null) {
            // A hold can commit after the queue selection but before the exact track is locked.
            if (await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token, ignoreHold: true) is not null)
                return null;
            var stranded = await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token, ignoreHold: true, ignoreWorkflowVersion: true);
            if (stranded is not null)
                await SetEncStateAsync(db, tx, stranded, ProductState.Error, "ENC_SCHEDULED_ATTEMPT_ENDED", token);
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

    /// <summary>Records an exact failure or returns the original receipt for a matching replay.</summary>
    internal async Task<JobReceipt?> FailAsync(Guid jobId, JobLease lease, string workerSid, JobFailureCode failure, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);

        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || job.OperationId != lease.OperationId)
            return null;

        var attempt = await db.QuerySingleOrDefaultAsync<AttemptRow>(new CommandDefinition("""
            SELECT receipt_kind AS Kind, receipt_state AS State, receipt_failure AS Failure
            FROM dbo.ScheduledJobAttempt
            WHERE lease_id = @LeaseId AND job_id = @JobId AND instance_id = @InstanceId AND worker_sid = @WorkerSid;
            """, new { JobId = jobId, lease.LeaseId, lease.InstanceId, WorkerSid = workerSid }, tx, cancellationToken: token));
        if (attempt is null)
            return null;
        if (attempt.Kind.HasValue)
            return attempt.Kind == FailedReceipt && attempt.Failure == failure ? new JobReceipt(attempt.State!.Value) : null;

        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;

        var next = job.Attempt >= job.MaxAttempts || failure == JobFailureCode.ExecutionNotImplemented
            ? ScheduledJobState.Failed : ScheduledJobState.Pending;
        await ResolveAttemptAsync(db, tx, job, now, next, FailedReceipt, failure, token);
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
            var member = await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token, ignoreHold: true, ignoreWorkflowVersion: true);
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

    /// <summary>Resumes a recurrence suspended after reporting a permanent implementation failure.</summary>
    internal async Task<bool> ResumeRecurrenceAsync(Guid id, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        return await db.ExecuteAsync(new CommandDefinition("""
            UPDATE j SET last_failure = NULL
            FROM dbo.ScheduledJob j WITH (UPDLOCK)
            WHERE j.job_id = @Id AND j.job_type IN (4, 6, 11) AND j.state = 3 AND j.last_failure = @Failure
              AND NOT EXISTS (SELECT 1 FROM dbo.ScheduledJob newer WITH (HOLDLOCK)
                  WHERE newer.job_type = j.job_type AND
                    (newer.created_at_utc > j.created_at_utc OR newer.created_at_utc = j.created_at_utc AND newer.job_id > j.job_id));
            """, new { Id = id, Failure = (int)JobFailureCode.ExecutionNotImplemented }, cancellationToken: token)) == 1;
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
        // Detection admission comes from an external tick. Other recurrence types retain their existing policy.
        if (!IsDetection(type) && (last?.LastFailure == JobFailureCode.ExecutionNotImplemented ||
            last is not null && last.CreatedAtUtc.AddMinutes(1) > now))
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
                scan_after_utc, scan_through_utc, attempt, max_attempts, work_key)
            VALUES (@JobId, @OperationId, @JobType, @State, @CreatedAtUtc, @AvailableAtUtc,
                @ScanAfterUtc, @ScanThroughUtc, @Attempt, @MaxAttempts, 'recurrence');
            """, job, tx, cancellationToken: token));
        return job;
    }

    /// <summary>Records the lease receipt and updates or requeues its job in the caller's transaction.</summary>
    /// <param name="db">Open System database connection.</param>
    /// <param name="tx">Transaction holding the job lock and any associated workflow writes.</param>
    /// <param name="job">Locked job and its current lease.</param>
    /// <param name="now">Database UTC time used for the receipt and retry schedule.</param>
    /// <param name="next">State to record on the job and receipt.</param>
    /// <param name="receiptKind">Indicates completion, failure or expiry.</param>
    /// <param name="failure">Failure code when the attempt did not complete successfully.</param>
    /// <param name="token">Cancels the SQL writes before commit.</param>
    /// <param name="resultHash">SHA-256 of an accepted result body, if the operation has one.</param>
    private async Task ResolveAttemptAsync(SqlConnection db, SqlTransaction tx, JobRow job, DateTimeOffset now, ScheduledJobState next,
        int receiptKind, JobFailureCode? failure, CancellationToken token, byte[]? resultHash = null) {
        if (IsEncJob(job.JobType) &&
            (next is ScheduledJobState.Failed or ScheduledJobState.Cancelled)) {
            var member = await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token, ignoreHold: true, ignoreWorkflowVersion: true);
            if (member is not null)
                await SetEncStateAsync(db, tx, member, ProductState.Error, "ENC_SCHEDULED_ATTEMPT_ENDED", token);
        }

        if (job.JobType == ScheduledJobType.BuildEncSnapshot && next == ScheduledJobState.Failed) {
            // Keep the replay boundary and require a newer matching edit before starting another automatic snapshot.
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE r SET last_snapshot_attempt_utc = parsed.bound
                FROM dbo.EncPackageReplay r
                JOIN dbo.ScheduledJob w ON w.work_key = r.source_dataset_name AND w.job_id = @JobId
                CROSS APPLY (SELECT TRY_CONVERT(datetime2(7), JSON_VALUE(w.payload, '$.ThroughUtc'), 127) AS bound) parsed
                WHERE JSON_VALUE(w.payload, '$.Manual') = 'false' AND parsed.bound >= r.scan_from_utc
                  AND (r.last_snapshot_attempt_utc IS NULL OR r.last_snapshot_attempt_utc < parsed.bound);
                """, new { job.JobId }, tx, cancellationToken: token));
        }

        var retry = next == ScheduledJobState.Pending;
        var seconds = Math.Min(options.Value.RetryLimitSeconds, 5 * Math.Pow(2, job.Attempt - 1));
        var available = retry ? now.AddSeconds(seconds) : job.AvailableAtUtc;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ScheduledJobAttempt
            SET receipt_kind = @ReceiptKind, receipt_state = @State, receipt_failure = @Failure,
                received_at_utc = @Now, result_sha256 = @ResultHash
            WHERE lease_id = @LeaseId;
            UPDATE dbo.ScheduledJob
            SET state = @State, available_at_utc = @Available, finished_at_utc = @Finished,
                lease_id = NULL, lease_expires_at_utc = NULL, last_failure = @Failure
            WHERE job_id = @JobId;
            """, new { job.JobId, job.LeaseId, ReceiptKind = receiptKind, State = (int)next, Failure = (int?)failure, Now = now, ResultHash = resultHash,
                Available = available, Finished = retry ? (DateTimeOffset?)null : now }, tx, cancellationToken: token));
    }

    private static bool IsEncJob(ScheduledJobType type) => type is ScheduledJobType.ExportEncMember or ScheduledJobType.ValidateEncMember;

    internal static bool IsMaintenanceJob(ScheduledJobType type) =>
        type == ScheduledJobType.ReconcileAcceptedPackages;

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

    /// <summary>Reads an accepted result after the caller has verified attempt ownership.</summary>
    /// <param name="db">Open System database connection.</param>
    /// <param name="tx">Transaction holding the job lock.</param>
    /// <param name="leaseId">Lease whose completion might be replayed.</param>
    /// <param name="token">Cancels the receipt lookup.</param>
    /// <returns>The completion, including acknowledgements with no body digest, or null if none was accepted.</returns>
    private static Task<CompletionReceipt?> ReadCompletionAsync(SqlConnection db, SqlTransaction tx, Guid leaseId, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<CompletionReceipt>(new CommandDefinition("""
            SELECT result_sha256 AS Hash FROM dbo.ScheduledJobAttempt
            WHERE lease_id = @LeaseId AND receipt_kind = @Completed AND receipt_state = @Succeeded;
            """, new { LeaseId = leaseId, Completed = CompletedReceipt, Succeeded = (int)ScheduledJobState.Succeeded }, tx, cancellationToken: token));

    /// <summary>Distinguishes hashless acknowledgements from receipts for submitted result bodies.</summary>
    private sealed class CompletionReceipt
    {
        /// <summary>SHA-256 of the accepted body, or null when the operation has no result body.</summary>
        public byte[]? Hash { get; init; }

        /// <summary>Checks that a replay carries the same body digest as the original completion.</summary>
        /// <param name="hash">Digest of the replayed result body, if present.</param>
        /// <returns>Whether both receipts describe the same accepted input.</returns>
        public bool Matches(byte[]? hash) =>
            Hash is null ? hash is null : hash is not null && Hash.AsSpan().SequenceEqual(hash);
    }

    private sealed class AttemptRow
    {
        public int? Kind { get; init; }
        public ScheduledJobState? State { get; init; }
        public JobFailureCode? Failure { get; init; }
    }
}
