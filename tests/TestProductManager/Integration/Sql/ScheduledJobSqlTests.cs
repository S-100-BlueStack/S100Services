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

    /// <summary>Concurrent external starts coalesce the active scan and only one claimant owns it.</summary>
    [DpcSqlFact]
    public async Task ConcurrentClaimsAndLostResponsesAreIdempotent() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var repository = db.CreateScheduledJobs();
        Assert.Null(await repository.ClaimAsync(Request(), WorkerSid, default));
        var requests = Enumerable.Range(0, 8).Select(_ => Request()).ToArray();
        var claimed = await Task.WhenAll(requests.Select(request => repository.StartDetectionAsync(request, WorkerSid, default)));
        var job = Assert.Single(claimed.OfType<ClaimedJob>());
        var matching = Assert.Single(requests, request => request.InstanceId == job.Lease.InstanceId);
        var replay = await repository.StartDetectionAsync(matching, WorkerSid, default);
        Assert.Equal(job.JobId, replay?.JobId);
        Assert.Equal(job.Lease, replay?.Lease);
        Assert.Single(await repository.ListAsync(activeOnly: true, default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ScheduledJobAttempt;"));

        Assert.Null(await repository.CheckLeaseAsync(job.JobId, job.Lease, OtherSid, true, default));
        Assert.NotNull(await repository.CheckLeaseAsync(job.JobId, job.Lease, WorkerSid, true, default));
        var result = new BathymetricScanResult(job.Lease, job.BathymetricScan!, []);
        Assert.Null(await repository.SubmitBathymetricScanAsync(job.JobId, OtherSid, result, [], default));
        Assert.Null(await repository.SubmitBathymetricScanAsync(job.JobId, WorkerSid,
            result with { Window = result.Window with { ThroughUtc = result.Window.ThroughUtc.AddSeconds(1) } }, [], default));
        Assert.Equal(0, await CheckpointCountAsync(db));
        var receipt = await repository.SubmitBathymetricScanAsync(job.JobId, WorkerSid, result, [], default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await repository.SubmitBathymetricScanAsync(job.JobId, WorkerSid, result, [], default));
        Assert.Null(await repository.FailAsync(job.JobId, job.Lease, WorkerSid, JobFailureCode.ExecutionFailed, default));
        Assert.Null(await repository.StartDetectionAsync(matching, WorkerSid, default));
        Assert.Equal(1, await CheckpointCountAsync(db));
        Assert.Equal(job.BathymetricScan!.ThroughUtc.UtcDateTime,
            await db.QueryAsync<DateTime>("SELECT last_successful_run_utc FROM dbo.JobRunState WHERE job_name = @Key;", new { Key = ScheduledJobRepository.BathymetricCheckpointKey }));
    }

    /// <summary>An expired attempt cannot acknowledge work, and its replacement keeps the same plan.</summary>
    [DpcSqlFact]
    public async Task ExpiredAttemptCannotOverrideRecoveryOrCancellation() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var repository = db.CreateScheduledJobs();

        var job = Assert.IsType<ClaimedJob>(await repository.StartDetectionAsync(Request(), WorkerSid, default));
        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob
            SET lease_expires_at_utc = DATEADD(second, -1, TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
            WHERE job_id = @JobId;
            """, job);
        Assert.Null(await repository.SubmitBathymetricScanAsync(job.JobId, WorkerSid, new(job.Lease, job.BathymetricScan!, []), [], default));
        Assert.Null(await repository.StartDetectionAsync(Request(), OtherSid, default));
        Assert.Equal(JobFailureCode.LeaseExpired, (await repository.GetAsync(job.JobId, default))?.LastFailure);

        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob SET available_at_utc = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')
            WHERE job_id = @JobId;
            """, job);
        var replacement = Assert.IsType<ClaimedJob>(await repository.StartDetectionAsync(Request(), OtherSid, default));
        Assert.Equal(job.JobId, replacement.JobId);
        Assert.Equal(job.Lease.OperationId, replacement.Lease.OperationId);
        Assert.NotEqual(job.Lease.LeaseId, replacement.Lease.LeaseId);
        Assert.Equal(job.BathymetricScan, replacement.BathymetricScan);
        Assert.Equal(2, replacement.Attempt);

        Assert.True(await repository.CancelAsync(job.JobId, default));
        Assert.Null(await repository.CheckLeaseAsync(job.JobId, replacement.Lease, OtherSid, true, default));
        Assert.Null(await repository.SubmitBathymetricScanAsync(job.JobId, OtherSid, new(replacement.Lease, replacement.BathymetricScan!, []), [], default));
        Assert.Null(await repository.StartDetectionAsync(Request(), WorkerSid, default));
        Assert.Equal(0, await CheckpointCountAsync(db));
    }

    /// <summary>A checkpoint changed while a job ran cannot be overwritten by its result.</summary>
    [DpcSqlFact]
    public async Task CompetingCheckpointRejectsScan() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var repository = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await repository.StartDetectionAsync(Request(), WorkerSid, default));
        await db.Workflows.SetSuccessfulRunUtcAsync(ScheduledJobRepository.BathymetricCheckpointKey, job.BathymetricScan!.ThroughUtc.UtcDateTime.AddSeconds(1));

        Assert.Null(await repository.SubmitBathymetricScanAsync(job.JobId, WorkerSid, new(job.Lease, job.BathymetricScan!, []), [], default));
        Assert.Equal(1, await CheckpointCountAsync(db));
    }

    /// <summary>A failed detection preserves the checkpoint and a subsequent external tick can start a new scan.</summary>
    [DpcSqlFact]
    public async Task PermanentFailureDoesNotControlExternalCadence() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await queue.StartDetectionAsync(Request(), WorkerSid, default));
        Assert.Equal(ScheduledJobState.Failed, (await queue.FailAsync(job.JobId, job.Lease, WorkerSid, JobFailureCode.ExecutionNotImplemented, default))?.State);
        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob SET created_at_utc = DATEADD(hour, -1, created_at_utc) WHERE job_id = @JobId;
            """, job);
        Assert.Null(await queue.ClaimAsync(Request(), WorkerSid, default));
        Assert.False(await queue.ResumeRecurrenceAsync(job.JobId, default));
        var next = Assert.IsType<ClaimedJob>(await queue.StartDetectionAsync(Request(), WorkerSid, default));
        Assert.NotEqual(job.JobId, next.JobId);
        Assert.Equal(0, await CheckpointCountAsync(db));
    }

    /// <summary>The development reset clears the job, attempt and accounting together in foreign-key order.</summary>
    [DpcSqlFact]
    public async Task ResetClearsLeasedScanAndEvidence() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await queue.StartDetectionAsync(Request(), WorkerSid, default));
        Assert.NotNull(await queue.SubmitBathymetricScanAsync(job.JobId, WorkerSid, new(job.Lease, job.BathymetricScan!, []), [], default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ScheduledJobAttempt WHERE job_id = @JobId AND result_sha256 IS NOT NULL;", job));
        await db.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "DpcMigrations", "Clear-All-Tables.sql")));
        Assert.Empty(await queue.ListAsync(false, default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ScheduledJobAttempt;"));
        Assert.Null(await queue.CheckLeaseAsync(job.JobId, job.Lease, WorkerSid, true, default));
    }

    private static ClaimJobRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.DetectBathymetricChanges);

    private static Task<int> CheckpointCountAsync(DpcSqlDatabase db) =>
        db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE job_name = @Key;", new { Key = ScheduledJobRepository.BathymetricCheckpointKey });
}
