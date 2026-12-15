using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Commits queue ownership, attempt receipts and bathymetric scan progress in the System database.</summary>
/// <param name="connections">Factory for connections to the API-owned System database.</param>
/// <param name="options">Lease, recurrence and retry policy.</param>
/// <param name="logger">Reports recovery of expired execution attempts.</param>
public sealed partial class ScheduledJobRepository(DbConnectionFactory connections, IOptions<ScheduledJobOptions> options, ILogger<ScheduledJobRepository> logger)
{
    private const int CompletedReceipt = 1;
    private const int FailedReceipt = 2;
    private const int ExpiredReceipt = 3;
    /// <summary>Shared bounded budget for snapshot, compiler and validator reservations.</summary>
    internal int AttemptBudget => options.Value.MaxAttempts;

    private const string Health = """
        CONVERT(bit, CASE WHEN j.state = 1 AND j.lease_expires_at_utc <= SYSUTCDATETIME() THEN 1 ELSE 0 END) AS LeaseExpired,
        CONVERT(bit, CASE WHEN j.state = 0 AND j.available_at_utc <= DATEADD(minute,-5,SYSUTCDATETIME()) THEN 1 ELSE 0 END) AS LongPending,
        CASE WHEN j.state = 0 THEN CASE
            WHEN EXISTS (SELECT 1 FROM dbo.Job busy WHERE busy.job_type = j.job_type AND busy.finished_at_utc IS NULL
                AND busy.state = 1 AND busy.lease_expires_at_utc > SYSUTCDATETIME()) THEN 'Busy'
            WHEN EXISTS (SELECT 1 FROM dbo.JobRunState seen WHERE seen.job_name = CONCAT('Capability:',j.job_type)
                AND seen.last_successful_run_utc >= DATEADD(minute,-5,SYSUTCDATETIME())) THEN 'RecentlyObserved'
            ELSE 'NotRecentlyObserved' END END AS CapabilityObservation
        """;
    private const string Columns = """
        j.job_id AS JobId, j.operation_id AS OperationId, j.job_type AS JobType, j.state AS State,
        j.created_at_utc AS CreatedAtUtc, j.available_at_utc AS AvailableAtUtc, j.finished_at_utc AS FinishedAtUtc,
        j.attempt AS Attempt, j.max_attempts AS MaxAttempts, j.cancellation_requested AS CancellationRequested,
        j.last_failure AS LastFailure, j.revision_id AS RevisionId, j.package_id AS PackageId,
        j.lease_id AS LeaseId, j.lease_expires_at_utc AS LeaseExpiresAtUtc
        """;

    // Package identity remains available from its original snapshot job even after the active package row is removed.
    private const string StatusTarget = """
        CASE
            WHEN j.job_type IN (2, 3) AND j.revision_id IS NOT NULL THEN p.dataset_name
            WHEN j.job_type IN (11, 12) OR (j.job_type = 6 AND j.package_id IS NULL AND t.product_specification = 'S102') THEN COALESCE(p.dataset_name, JSON_VALUE(j.payload, '$.DatasetName'))
        END AS DatasetName,
        CASE
            WHEN j.job_type IN (2, 3) THEN t.product_specification
            WHEN j.job_type IN (1, 11, 12) OR (j.job_type = 6 AND j.package_id IS NULL AND t.product_specification = 'S102') THEN 'S102'
            WHEN j.job_type = 7 THEN 'S101'
        END AS TargetSpecification,
        CASE
            WHEN j.job_type = 2 AND j.revision_id IS NULL THEN j.work_key
            WHEN j.job_type IN (2, 3, 10) OR (j.job_type = 6 AND j.package_id IS NOT NULL) THEN COALESCE(ep.source_dataset_name, snapshot.work_key,
                JSON_VALUE(j.payload, '$.SourceDatasetName'),
                CASE WHEN j.job_type = 10 THEN JSON_VALUE(j.payload, '$.DatasetName')
                     WHEN t.product_specification = 'S101' THEN p.dataset_name END)
        END AS PackageName,
        CASE WHEN j.job_type IN (2, 3, 11) OR (j.job_type = 6 AND j.package_id IS NULL) THEN j.revision_id
             WHEN j.job_type = 12 THEN TRY_CONVERT(uniqueidentifier, JSON_VALUE(j.payload, '$.Members[0].RevisionId'))
        END AS TargetRevisionId
        """;
    private const string StatusJoins = """
        LEFT JOIN dbo.ProductRevision r ON r.product_revision_id = j.revision_id
        LEFT JOIN dbo.ProductExportTrack t ON t.product_export_track_id = r.product_export_track_id
        LEFT JOIN dbo.Product p ON p.product_id = t.product_id
        LEFT JOIN dbo.EncPackage ep ON ep.package_id = j.package_id
        LEFT JOIN dbo.Job snapshot ON snapshot.job_id = j.package_id AND snapshot.job_type = 2 AND snapshot.revision_id IS NULL
        """;

    /// <summary>Lists recent jobs and optionally restricts the result to queued or leased work.</summary>
    /// <param name="activeOnly">Whether to exclude terminal jobs.</param>
    /// <param name="token">Cancels the SQL read.</param>
    /// <param name="packageId">Optional exact ENC package whose member jobs should be returned.</param>
    /// <param name="datasetName">Optional dataset name.</param>
    /// <param name="specification">Optional specification of the dataset or scan source.</param>
    /// <param name="packageName">Optional canonical ENC package name.</param>
    /// <param name="revisionId">Optional exact revision targeted by a dataset job.</param>
    /// <param name="includePackageJobs">When filtering by dataset name, also includes package-level work whose S-101 source has that name.</param>
    /// <returns>Up to 100 jobs with the newest first.</returns>
    public async Task<IReadOnlyList<ScheduledJobStatus>> ListAsync(bool activeOnly, CancellationToken token, Guid? packageId = null,
        string? datasetName = null, ProductSpecification? specification = null, string? packageName = null, Guid? revisionId = null, bool includePackageJobs = false) {
        await using var db = (SqlConnection)connections.Create();
        var rows = await db.QueryAsync<JobRow>(new CommandDefinition($"""
            SELECT TOP (100) * FROM (
                SELECT {Columns}, {Health}, {StatusTarget} FROM dbo.Job j
                {StatusJoins}
                WHERE (@ActiveOnly = 0 OR j.finished_at_utc IS NULL)
                  AND (@PackageId IS NULL OR j.package_id = @PackageId)
            ) jobs
            WHERE (@DatasetName IS NULL OR DatasetName = @DatasetName
                OR (@IncludePackageJobs = 1 AND DatasetName IS NULL AND PackageName = @DatasetName))
              AND (@Specification IS NULL OR TargetSpecification = @Specification)
              AND (@PackageName IS NULL OR PackageName = @PackageName)
              AND (@RevisionId IS NULL OR TargetRevisionId = @RevisionId)
            ORDER BY CreatedAtUtc DESC, JobId DESC;
            """, new { ActiveOnly = activeOnly, PackageId = packageId, DatasetName = datasetName, Specification = specification?.ToString(), PackageName = packageName, RevisionId = revisionId, IncludePackageJobs = includePackageJobs }, cancellationToken: token));
        return await WithDeliveriesAsync(db, rows.Select(row => row.Status()).ToArray(), token);
    }

    /// <summary>Reads queue status without exposing the current lease or worker identity.</summary>
    /// <param name="jobId">Identifier returned by the API.</param>
    /// <param name="token">Cancels the SQL read.</param>
    /// <returns>The job, or null when the job does not exist.</returns>
    public async Task<ScheduledJobStatus?> GetAsync(Guid jobId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        var row = await db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
            SELECT {Columns}, {Health}, {StatusTarget} FROM dbo.Job j
            {StatusJoins}
            WHERE j.job_id = @JobId;
            """, new { JobId = jobId }, cancellationToken: token));
        if (row is null) return null;
        return (await WithDeliveriesAsync(db, [row.Status()], token))[0];
    }

    private static async Task<ScheduledJobStatus[]> WithDeliveriesAsync(SqlConnection db, ScheduledJobStatus[] jobs, CancellationToken token) {
        var ids = jobs.Where(job => IsPublication(job.JobType)).Select(job => job.JobId).ToArray();
        if (ids.Length == 0) return jobs;
        // A later rejection or reconciliation belongs to the original job even after the active snapshot is retired.
        var evidence = await db.QueryAsync<JobDelivery>(new CommandDefinition("""
            SELECT d.job_id AS JobId, d.delivery_id AS DeliveryId, d.product_revision_id AS RevisionId,
                   p.dataset_name AS DatasetName, t.product_specification AS ProductSpecification, d.status AS Status,
                   CASE JSON_VALUE(j.payload, '$.Mode') WHEN '1' THEN 'Simulation' WHEN '2' THEN 'Live' ELSE 'Unknown' END AS Mode
            FROM dbo.ProductDelivery d
            JOIN dbo.Job j ON j.job_id = d.job_id
            JOIN dbo.ProductExportTrack t ON t.product_export_track_id = d.product_export_track_id
            JOIN dbo.Product p ON p.product_id = t.product_id
            WHERE d.job_id IN @Ids
            ORDER BY d.job_id, p.dataset_name, d.delivery_id;
            """, new { Ids = ids }, cancellationToken: token));
        var byJob = evidence.ToLookup(item => item.JobId);
        return jobs.Select(job => job with { Deliveries = byJob[job.JobId].ToArray() }).ToArray();
    }

    /// <summary>Coalesces a due scan and leases at most one execution to the requesting identity.</summary>
    /// <param name="request">One free slot and its replayable claim identifier.</param>
    /// <param name="workerSid">Authenticated Windows SID obtained by the API.</param>
    /// <param name="token">Cancels the transaction before commit.</param>
    /// <returns>The current lease for this claim, or null if no assignable work exists.</returns>
    public async Task<ClaimedJob?> ClaimAsync(ClaimJobRequest request, string workerSid, CancellationToken token) {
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

        var parameters = new { JobType = (int)request.Capability, WorkerSid = workerSid, request.InstanceId, request.RequestId };
        // The capability application lock serializes observations across API instances.
        // Record at most one poll per minute while work is waiting, even if a hold prevents assignment.
        await db.ExecuteAsync(new CommandDefinition("""
            DECLARE @Name nvarchar(256) = CONCAT('Capability:', @JobType), @At datetime2(7) = SYSUTCDATETIME();
            IF EXISTS (SELECT 1 FROM dbo.Job WHERE job_type = @JobType AND finished_at_utc IS NULL AND state = 0)
            BEGIN
                UPDATE dbo.JobRunState SET last_successful_run_utc = @At
                WHERE job_name = @Name AND last_successful_run_utc < DATEADD(minute,-1,@At);
                IF NOT EXISTS (SELECT 1 FROM dbo.JobRunState WHERE job_name = @Name)
                    INSERT dbo.JobRunState(job_name,last_successful_run_utc) VALUES (@Name,@At);
            END
            """, parameters, tx, cancellationToken: token));
        var priorClaim = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT lease_id FROM dbo.JobReceipt
            WHERE worker_sid = @WorkerSid AND instance_id = @InstanceId AND request_id = @RequestId;
            """, parameters, tx, cancellationToken: token));
        if (priorClaim.HasValue) {
            var prior = await db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
                SELECT {Columns} FROM dbo.Job j WITH (UPDLOCK)
                WHERE j.lease_id = @LeaseId AND j.job_type = @JobType;
                """, new { LeaseId = priorClaim, parameters.JobType }, tx, cancellationToken: token));
            var observedAt = await UtcNowAsync(db, tx, token);
            return prior is { CancellationRequested: false } && prior.LeaseExpiresAtUtc > observedAt
                ? await ClaimContractAsync(db, tx, prior, request.InstanceId, observedAt, token) : null;
        }

        var job = await db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
            SELECT TOP (1) {Columns} FROM dbo.Job j WITH (UPDLOCK)
            WHERE j.job_type = @JobType AND j.finished_at_utc IS NULL
              AND (j.state = 0 AND j.available_at_utc <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00') OR j.lease_expires_at_utc <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
              AND (j.state <> 0 OR NOT EXISTS (
                 SELECT 1 FROM dbo.ProductRevision r
                 JOIN dbo.ProductExportTrackFreezeHold h ON h.product_export_track_id = r.product_export_track_id
                 WHERE r.product_revision_id = j.revision_id AND j.job_type IN (2, 3)))
              AND (j.state <> 0 OR j.job_type <> 11 OR NOT EXISTS (
                 SELECT 1 FROM dbo.Product p
                 JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id AND t.product_specification = 'S102'
                 LEFT JOIN dbo.ProductExportTrackFreezeHold h ON h.product_export_track_id = t.product_export_track_id
                 WHERE p.dataset_name = j.work_key AND (t.state = 6 OR h.product_export_track_id IS NOT NULL)))
            ORDER BY CASE WHEN j.state = 1 THEN 0 ELSE 1 END, j.available_at_utc, j.created_at_utc, j.job_id;
            """, parameters, tx, cancellationToken: token));
        var now = await UtcNowAsync(db, tx, token);

        if (job is not null && job.LeaseExpiresAtUtc <= now) {
            var nextState = ExpiryState(job);
            await ResolveAttemptAsync(db, tx, job, now, nextState, ExpiredReceipt, JobFailureCode.LeaseExpired, token);
            await tx.CommitAsync(CancellationToken.None);
            logger.LogWarning("API recovered expired job lease. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}. State: {State}.", job.JobId, job.JobType, job.Attempt, nextState);
            return null;
        }

        if (job is null || job.State != ScheduledJobState.Pending || job.AvailableAtUtc > now) {
            await tx.CommitAsync(token);
            return null;
        }

        var encPlan = IsEncMember(job) ? await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token) : null;
        if (IsEncMember(job) && encPlan is null) {
            // A hold can commit after the queue selection but before the exact track is locked.
            if (await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token, ignoreHold: true) is not null)
                return null;
            var stranded = await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token, ignoreHold: true, ignoreWorkflowVersion: true);
            if (stranded is not null)
                await SetEncStateAsync(db, tx, stranded, ProductState.Error, "ENC_SCHEDULED_ATTEMPT_ENDED", token);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Job SET state = 5, finished_at_utc = @Now WHERE job_id = @JobId;
                """, new { job.JobId, Now = now }, tx, cancellationToken: token));
            await tx.CommitAsync(CancellationToken.None);
            return null;
        }

        // Older API builds queued validation for S-57. Retire that work before issuing a lease.
        if (job.JobType == ScheduledJobType.ValidateDataset && encPlan is { Specification: "S57" }) {
            var compiled = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT CONVERT(bit, CASE WHEN EXISTS (
                    SELECT 1 FROM dbo.Job e JOIN dbo.ProductArtifact a ON a.product_revision_id = e.revision_id
                    WHERE e.job_type = 2 AND e.state = 2 AND e.package_id = @PackageId AND e.revision_id = @RevisionId
                      AND a.product_artifact_id = @ExchangeSetId AND a.artifact_kind = 'ExchangeSet' AND DATALENGTH(a.content) > 0
                      AND NOT EXISTS (SELECT 1 FROM dbo.ProductDelivery d WITH (UPDLOCK,HOLDLOCK)
                          WHERE d.product_revision_id = e.revision_id AND d.status <> 'NotDelivered')
                ) THEN 1 ELSE 0 END);
                """, new { encPlan.PackageId, encPlan.RevisionId, encPlan.ExchangeSetId }, tx, cancellationToken: token));
            await SetEncStateAsync(db, tx, encPlan, compiled ? ProductState.ReadyForDistribution : ProductState.Error,
                compiled ? null : "ENC_SCHEDULED_ATTEMPT_ENDED", token);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Job SET state = @Superseded, finished_at_utc = @Now WHERE job_id = @JobId AND state = 0;
                """, new { job.JobId, Superseded = ScheduledJobState.Superseded, Now = now }, tx, cancellationToken: token));
            await tx.CommitAsync(CancellationToken.None);
            return null;
        }

        var leaseId = Guid.NewGuid();
        var expires = now.AddSeconds(options.Value.LeaseSeconds);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Job
            SET state = 1, attempt = attempt + 1, lease_id = @LeaseId, lease_expires_at_utc = @Expires
            WHERE job_id = @JobId;
            INSERT dbo.JobReceipt(lease_id, job_id, instance_id, request_id, worker_sid, claimed_at_utc)
            VALUES (@LeaseId, @JobId, @InstanceId, @RequestId, @WorkerSid, @Now);
            """, new { job.JobId, LeaseId = leaseId, Expires = expires, request.InstanceId, request.RequestId, WorkerSid = workerSid, Now = now },
            tx, cancellationToken: token));
        await tx.CommitAsync(CancellationToken.None);
        return new ClaimedJob(job.JobId, job.JobType, new JobLease(request.InstanceId, job.OperationId, leaseId),
            expires - now, job.Attempt + 1) { EncMember = encPlan?.Plan() };
    }

    /// <summary>Verifies the exact execution lease and optionally renews it.</summary>
    /// <param name="jobId">Queue job being executed.</param>
    /// <param name="lease">Operation and attempt issued to this worker.</param>
    /// <param name="workerSid">Authenticated Windows SID obtained by the API.</param>
    /// <param name="renew">Whether to extend the lease from SQL Server's current UTC time.</param>
    /// <param name="token">Cancels the database operation.</param>
    /// <returns>Lease status, or null for a cancelled, expired or unowned attempt.</returns>
    public async Task<JobLeaseStatus?> CheckLeaseAsync(Guid jobId, JobLease lease, string workerSid, bool renew, CancellationToken token) =>
        (await CheckLeaseDetailsAsync(jobId, lease, workerSid, renew, token))?.Status;

    /// <summary>Returns the verified lease, job type and current member plan from the same SQL transaction.</summary>
    /// <param name="jobId">Queue job being executed.</param>
    /// <param name="lease">Operation and attempt issued to this worker.</param>
    /// <param name="workerSid">Authenticated Windows SID.</param>
    /// <param name="renew">Whether to extend the lease.</param>
    /// <param name="token">Cancels the SQL operation.</param>
    /// <returns>Verified SQL context, or null when the attempt is no longer eligible.</returns>
    internal async Task<CheckedLease?> CheckLeaseDetailsAsync(Guid jobId, JobLease lease, string workerSid, bool renew, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);

        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || !await OwnsAttemptAsync(db, tx, job, lease, workerSid, token))
            return null;
        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;
        var member = IsEncMember(job) ? await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token) : null;
        if (IsEncMember(job) && (member is null || job.JobType == ScheduledJobType.ValidateDataset && member.Specification != "S101"))
            return null;

        var expires = job.LeaseExpiresAtUtc!.Value;
        if (renew) {
            var proposed = now.AddSeconds(options.Value.LeaseSeconds);
            if (proposed > expires) {
                expires = proposed;
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.Job SET lease_expires_at_utc = @Expires WHERE job_id = @JobId;
                    """, new { Expires = expires, JobId = jobId }, tx, cancellationToken: token));
            }
        }
        await tx.CommitAsync(CancellationToken.None);
        return new(new JobLeaseStatus(expires - now), job.JobType, member?.Plan(),
            job.JobType == ScheduledJobType.CatalogueDataset && job.PackageId is null && job.RevisionId.HasValue);
    }

    /// <summary>Internal SQL verification context; not part of the HTTP contract.</summary>
    /// <param name="Status">Remaining lease lifetime.</param>
    /// <param name="JobType">Verified job type.</param>
    /// <param name="EncMember">Current member reservation, if this job operates on a revision.</param>
    /// <param name="IsBathymetricApplication">Whether this application targets a standalone accepted revision rather than an ENC package.</param>
    internal sealed record CheckedLease(JobLeaseStatus Status, ScheduledJobType JobType, EncMemberPlan? EncMember, bool IsBathymetricApplication = false);

    /// <summary>Records an exact failure or returns the original receipt for a matching replay.</summary>
    internal async Task<JobReceipt?> FailAsync(Guid jobId, JobLease lease, string workerSid, JobFailureCode failure, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);

        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || job.OperationId != lease.OperationId || !AcceptsFailure(job.JobType, failure))
            return null;

        var attempt = await db.QuerySingleOrDefaultAsync<AttemptRow>(new CommandDefinition("""
            SELECT receipt_kind AS Kind, receipt_state AS State, receipt_failure AS Failure
            FROM dbo.JobReceipt
            WHERE lease_id = @LeaseId AND job_id = @JobId AND instance_id = @InstanceId AND worker_sid = @WorkerSid;
            """, new { JobId = jobId, lease.LeaseId, lease.InstanceId, WorkerSid = workerSid }, tx, cancellationToken: token));
        if (attempt is null)
            return null;
        if (attempt.Kind.HasValue)
            return attempt.Kind == FailedReceipt && attempt.Failure == failure ? new JobReceipt(attempt.State!.Value) : null;

        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;

        var next = IsPublication(job.JobType) ? ScheduledJobState.Failed : GetFailureState(job.Attempt, job.MaxAttempts, failure);
        await ResolveAttemptAsync(db, tx, job, now, next, FailedReceipt, failure, token);
        await tx.CommitAsync(CancellationToken.None);
        return new JobReceipt(next);
    }

    /// <summary>Determines retry eligibility for an exact failure receipt.</summary>
    /// <param name="attempt">Current attempt number.</param>
    /// <param name="maxAttempts">Configured attempt budget.</param>
    /// <param name="failure">Worker-reported failure classification.</param>
    /// <returns>Failed for deterministic rejection or exhausted attempts, otherwise Pending.</returns>
    internal static ScheduledJobState GetFailureState(int attempt, int maxAttempts, JobFailureCode failure) =>
        failure == JobFailureCode.BathymetricCancelled ? ScheduledJobState.Cancelled :
        attempt < maxAttempts && IsTransient(failure) ? ScheduledJobState.Pending : ScheduledJobState.Failed;

    /// <summary>Only known recoverable outcomes may reuse immutable work. Unknown classifications fail closed.</summary>
    private static bool IsTransient(JobFailureCode failure) => failure is JobFailureCode.ExecutionFailed or JobFailureCode.LeaseExpired or
        JobFailureCode.CompilerUnavailable or JobFailureCode.ValidatorUnavailable or JobFailureCode.TransferInterrupted or
        JobFailureCode.ExecutionTimeout or JobFailureCode.RegistrationUnavailable or JobFailureCode.BathymetricProductionFailed or
        JobFailureCode.BathymetricValidatorUnavailable or JobFailureCode.BathymetricArtifactUploadFailed;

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

        if (job.State == ScheduledJobState.Pending && IsEncMember(job)) {
            var member = await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token, ignoreHold: true, ignoreWorkflowVersion: true);
            if (member is not null)
                await SetEncStateAsync(db, tx, member, ProductState.Error, "ENC_SCHEDULED_ATTEMPT_ENDED", token);
        }
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Job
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
            SELECT {Columns} FROM dbo.Job j WITH (UPDLOCK) WHERE j.job_id = @JobId;
            """, new { JobId = jobId }, tx, cancellationToken: token));

    private static Task<bool> OwnsAttemptAsync(SqlConnection db, SqlTransaction tx, JobRow job, JobLease lease, string workerSid, CancellationToken token) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM dbo.JobReceipt WHERE lease_id = @LeaseId AND job_id = @JobId
                AND instance_id = @InstanceId AND worker_sid = @WorkerSid
            ) THEN 1 ELSE 0 END);
            """, new { job.JobId, lease.LeaseId, lease.InstanceId, WorkerSid = workerSid }, tx, cancellationToken: token));

    private static Task<DateTimeOffset> UtcNowAsync(SqlConnection db, SqlTransaction tx, CancellationToken token) =>
        db.ExecuteScalarAsync<DateTimeOffset>(new CommandDefinition("""
            SELECT TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            """, transaction: tx, cancellationToken: token));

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
        if (IsEncMember(job) &&
            (next is ScheduledJobState.Failed or ScheduledJobState.Cancelled)) {
            var member = await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token, ignoreHold: true, ignoreWorkflowVersion: true);
            if (member is not null)
                await SetEncStateAsync(db, tx, member, ProductState.Error, "ENC_SCHEDULED_ATTEMPT_ENDED", token);
        }

        var retry = next == ScheduledJobState.Pending;
        var seconds = Math.Min(options.Value.RetryLimitSeconds, 5 * Math.Pow(2, job.Attempt - 1));
        // The native writer can be unwinding after the lease expires. Allow its shutdown grace
        // before another worker verifies the authoritative versions and attachment.
        if (job.JobType == ScheduledJobType.CatalogueDataset && failure == JobFailureCode.LeaseExpired)
            seconds = Math.Max(30, seconds);
        var available = retry ? now.AddSeconds(seconds) : job.AvailableAtUtc;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.JobReceipt
            SET receipt_kind = @ReceiptKind, receipt_state = @State, receipt_failure = @Failure,
                received_at_utc = @Now, result_sha256 = @ResultHash
            WHERE lease_id = @LeaseId AND job_id = @JobId AND receipt_kind IS NULL;
            IF @@ROWCOUNT <> 1 THROW 51001, 'Attempt already resolved.', 1;
            UPDATE dbo.Job
            SET state = @State, available_at_utc = @Available, finished_at_utc = @Finished,
                lease_id = NULL, lease_expires_at_utc = NULL, last_failure = @Failure
            WHERE job_id = @JobId AND operation_id = @OperationId AND state = 1 AND lease_id = @LeaseId;
            IF @@ROWCOUNT <> 1 THROW 51002, 'Attempt no longer owns this job.', 1;
            """, new { job.JobId, job.OperationId, job.LeaseId, ReceiptKind = receiptKind, State = (int)next, Failure = (int?)failure, Now = now, ResultHash = resultHash,
                Available = available, Finished = retry ? (DateTimeOffset?)null : now }, tx, cancellationToken: token));
    }

    private static bool IsEncMember(JobRow job) =>
        job.RevisionId.HasValue && job.JobType is ScheduledJobType.ExportDataset or ScheduledJobType.ValidateDataset;

    private sealed class JobRow
    {
        public Guid JobId { get; init; }
        public Guid OperationId { get; init; }
        public ScheduledJobType JobType { get; init; }
        public ScheduledJobState State { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset AvailableAtUtc { get; init; }
        public DateTimeOffset? FinishedAtUtc { get; init; }
        public int Attempt { get; init; }
        public int MaxAttempts { get; init; }
        public bool CancellationRequested { get; init; }
        public JobFailureCode? LastFailure { get; init; }
        public Guid? LeaseId { get; init; }
        public DateTimeOffset? LeaseExpiresAtUtc { get; init; }

        public Guid? RevisionId { get; init; }
        /// <summary>Dataset identity projected only for operator status queries.</summary>
        public string? DatasetName { get; init; }
        public string? TargetSpecification { get; init; }
        public string? PackageName { get; init; }
        public Guid? PackageId { get; init; }
        public Guid? TargetRevisionId { get; init; }

        public bool CanUse(JobLease lease, DateTimeOffset now) =>
            State == ScheduledJobState.Running && !CancellationRequested && OperationId == lease.OperationId
            && LeaseId == lease.LeaseId && LeaseExpiresAtUtc > now;

        public ClaimedJob Claim(Guid instanceId, DateTimeOffset now) =>
            new(JobId, JobType, new JobLease(instanceId, OperationId, LeaseId!.Value), LeaseExpiresAtUtc!.Value - now, Attempt);

        public bool LeaseExpired { get; init; }
        public bool LongPending { get; init; }
        public string? CapabilityObservation { get; init; }

        public ScheduledJobStatus Status() =>
            new(JobId, OperationId, JobType, State, CreatedAtUtc, AvailableAtUtc, FinishedAtUtc, Attempt, MaxAttempts, CancellationRequested, LastFailure) {
                LeaseExpired = LeaseExpired, LongPending = LongPending, CapabilityObservation = CapabilityObservation,
                DatasetName = DatasetName,
                ProductSpecification = TargetSpecification is { } specification ? ProductSpecificationNames.Format(specification) : null,
                PackageName = PackageName,
                PackageId = PackageId,
                RevisionId = TargetRevisionId
            };
    }

    /// <summary>Reads an accepted result after the caller has verified attempt ownership.</summary>
    /// <param name="db">Open System database connection.</param>
    /// <param name="tx">Transaction holding the job lock.</param>
    /// <param name="leaseId">Lease whose completion might be replayed.</param>
    /// <param name="token">Cancels the receipt lookup.</param>
    /// <returns>The completion, including acknowledgements with no body digest, or null if none was accepted.</returns>
    private static Task<CompletionReceipt?> ReadCompletionAsync(SqlConnection db, SqlTransaction tx, Guid leaseId, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<CompletionReceipt>(new CommandDefinition("""
            SELECT result_sha256 AS Hash FROM dbo.JobReceipt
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
