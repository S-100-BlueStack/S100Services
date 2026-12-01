using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Scheduling;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises SQL locking and durable execution receipts in uniquely named disposable databases.</summary>
[Trait("Category", "Sql")]
public sealed class ScheduledJobSqlTests
{
    private const string WorkerSid = "S-1-5-21-1-2-3-1001";
    private const string OtherSid = "S-1-5-21-1-2-3-1002";

    /// <summary>Concurrent first polls coalesce the schedule and only one claimant owns the job.</summary>
    [DpcSqlTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentClaimsAndLostResponsesAreIdempotent(bool freshSchema) {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema);
        var repository = db.CreateScheduledJobs();
        var requests = Enumerable.Range(0, 8).Select(_ => Request()).ToArray();
        var claimed = await Task.WhenAll(requests.Select(request => repository.ClaimAsync(request, WorkerSid, default)));
        var job = Assert.Single(claimed.OfType<ClaimedJob>());
        var matching = Assert.Single(requests, request => request.InstanceId == job.Lease.InstanceId);
        var replay = await repository.ClaimAsync(matching, WorkerSid, default);
        Assert.Equal(job.JobId, replay?.JobId);
        Assert.Equal(job.Lease, replay?.Lease);
        Assert.Single(await repository.ListAsync(activeOnly: true, default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ScheduledJobAttempt;"));

        Assert.Null(await repository.CheckLeaseAsync(job.JobId, job.Lease, OtherSid, true, default));
        Assert.NotNull(await repository.CheckLeaseAsync(job.JobId, job.Lease, WorkerSid, true, default));
        Assert.Null(await repository.SubmitAsync(job.JobId, job.Lease, OtherSid, job.BathymetricScan, null, default));
        Assert.Null(await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid,
            job.BathymetricScan! with { ThroughUtc = job.BathymetricScan!.ThroughUtc.AddSeconds(1) }, null, default));
        Assert.Equal(0, await CheckpointCountAsync(db));

        Assert.Null(await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, null, default));
        Assert.False(await repository.RecordEmptyScanAsync(job.JobId, job.Lease, OtherSid, job.BathymetricScan, default));
        Assert.True(await repository.RecordEmptyScanAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, default));
        Assert.True(await repository.RecordEmptyScanAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, default));
        var receipt = await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, null, default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, null, default));
        Assert.Null(await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, null, JobFailureCode.ExecutionFailed, default));
        Assert.Null(await repository.ClaimAsync(matching, WorkerSid, default));
        Assert.Equal(1, await CheckpointCountAsync(db));
        Assert.Equal(job.BathymetricScan!.ThroughUtc.UtcDateTime,
            await db.QueryAsync<DateTime>("SELECT last_successful_run_utc FROM dbo.JobRunState WHERE job_name = @Key;", new { Key = ScheduledJobRepository.BathymetricCheckpointKey }));
    }

    /// <summary>An expired attempt cannot acknowledge work, and its replacement keeps the same plan.</summary>
    [DpcSqlFact]
    public async Task ExpiredAttemptCannotOverrideRecoveryOrCancellation() {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        var repository = db.CreateScheduledJobs();

        var job = Assert.IsType<ClaimedJob>(await repository.ClaimAsync(Request(), WorkerSid, default));
        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob
            SET lease_expires_at_utc = DATEADD(second, -1, TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
            WHERE job_id = @JobId;
            """, job);
        Assert.Null(await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, null, default));
        Assert.Null(await repository.ClaimAsync(Request(), OtherSid, default));
        Assert.Equal(JobFailureCode.LeaseExpired, (await repository.GetAsync(job.JobId, default))?.LastFailure);

        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob SET available_at_utc = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')
            WHERE job_id = @JobId;
            """, job);
        var replacement = Assert.IsType<ClaimedJob>(await repository.ClaimAsync(Request(), OtherSid, default));
        Assert.Equal(job.JobId, replacement.JobId);
        Assert.Equal(job.Lease.OperationId, replacement.Lease.OperationId);
        Assert.NotEqual(job.Lease.LeaseId, replacement.Lease.LeaseId);
        Assert.Equal(job.BathymetricScan, replacement.BathymetricScan);
        Assert.Equal(2, replacement.Attempt);

        Assert.True(await repository.CancelAsync(job.JobId, default));
        Assert.Null(await repository.CheckLeaseAsync(job.JobId, replacement.Lease, OtherSid, true, default));
        Assert.Null(await repository.SubmitAsync(job.JobId, replacement.Lease, OtherSid, replacement.BathymetricScan, null, default));
        Assert.Null(await repository.ClaimAsync(Request(), WorkerSid, default));
        Assert.Equal(0, await CheckpointCountAsync(db));
    }

    /// <summary>A checkpoint changed while a job ran cannot be overwritten by its result.</summary>
    [DpcSqlFact]
    public async Task CompetingCheckpointSupersedesScan() {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        var repository = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await repository.ClaimAsync(Request(), WorkerSid, default));
        await db.Workflows.SetSuccessfulRunUtcAsync(ScheduledJobRepository.BathymetricCheckpointKey, job.BathymetricScan!.ThroughUtc.UtcDateTime.AddSeconds(1));

        Assert.Null(await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, null, default));
        Assert.False(await repository.RecordEmptyScanAsync(job.JobId, job.Lease, OtherSid, job.BathymetricScan, default));
        Assert.True(await repository.RecordEmptyScanAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, default));
        Assert.True(await repository.RecordEmptyScanAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, default));
        var receipt = await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, null, default);
        Assert.Equal(ScheduledJobState.Superseded, receipt?.State);
        Assert.Equal(receipt, await repository.SubmitAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan, null, default));
        Assert.Equal(1, await CheckpointCountAsync(db));
    }

    /// <summary>A permanent implementation failure stops the recurrence even after another tick is due.</summary>
    [DpcSqlFact]
    public async Task PermanentFailureSuspendsRecurrence() {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        var queue = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), WorkerSid, default));
        Assert.Equal(ScheduledJobState.Failed, (await queue.SubmitAsync(job.JobId, job.Lease, WorkerSid,
            null, JobFailureCode.ExecutionNotImplemented, default))?.State);
        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob SET created_at_utc = DATEADD(hour, -1, created_at_utc) WHERE job_id = @JobId;
            """, job);
        Assert.Null(await queue.ClaimAsync(Request(), WorkerSid, default));
        Assert.Single(await queue.ListAsync(false, default));
    }

    /// <summary>The development reset clears the job, attempt and accounting together in foreign-key order.</summary>
    [DpcSqlFact]
    public async Task ResetClearsLeasedScanAndEvidence() {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        var queue = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), WorkerSid, default));
        Assert.True(await queue.RecordEmptyScanAsync(job.JobId, job.Lease, WorkerSid, job.BathymetricScan!, default));
        await db.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "DpcMigrations", "Clear-All-Tables.sql")));
        Assert.Empty(await queue.ListAsync(false, default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ScheduledJobEmptyScan;"));
        Assert.Null(await queue.CheckLeaseAsync(job.JobId, job.Lease, WorkerSid, true, default));
    }

    /// <summary>Preflight rejects missing checkpoint index before any scheduling DDL is applied.</summary>
    [DpcSqlFact]
    public async Task PreflightRejectsMissingCheckpointIndex() {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        await db.ExecuteAsync("DROP INDEX IX_JobRunState_JobNameId ON dbo.JobRunState;");
        var verification = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "DpcMigrations", "014_VerifyScheduledJobs.sql"));
        var failure = await Assert.ThrowsAsync<SqlException>(() =>
            db.ExecuteAsync(verification.Replace("@ExpectScheduler bit = 1", "@ExpectScheduler bit = 0", StringComparison.Ordinal)));
        Assert.Equal(51413, failure.Number);
    }

    private static ClaimJobRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.DetectBathymetricChanges);

    private static Task<int> CheckpointCountAsync(DpcSqlDatabase db) =>
        db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE job_name = @Key;", new { Key = ScheduledJobRepository.BathymetricCheckpointKey });
}
