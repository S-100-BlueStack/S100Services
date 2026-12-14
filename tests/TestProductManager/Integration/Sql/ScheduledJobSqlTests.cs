using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises the common queue, attempt ownership and durable archive checkpoint against disposable SQL.</summary>
public sealed class ScheduledJobSqlTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string OtherSid = "S-1-5-21-1-2-3-1002";

    /// <summary>Only one request creates active detection work and one claim owns it.</summary>
    [DpcSqlFact]
    public async Task EnqueueClaimAndReceiptAreIdempotent() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var workflow = CreateWorkflow(queue);
        var trigger = Guid.NewGuid();
        var ids = await Task.WhenAll(Enumerable.Repeat(0, 6).Select(_ => queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, trigger, default)));
        Assert.Single(ids.Distinct());
        Assert.Equal(ids[0], await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default));
        Assert.Null(Assert.IsType<ScheduledJobStatus>(await queue.GetAsync(ids[0], default)).DatasetName);
        Assert.Null(Assert.Single(await queue.ListAsync(true, default)).DatasetName);
        var requests = Enumerable.Range(0, 6).Select(_ => Request()).ToArray();
        var claims = await Task.WhenAll(requests.Select(request => queue.ClaimAsync(request, Sid, default)));
        var claim = Assert.Single(claims.OfType<ClaimedJob>());
        var request = Assert.Single(requests, value => value.InstanceId == claim.Lease.InstanceId);
        Assert.Equal(claim.Lease, (await queue.ClaimAsync(request, Sid, default))?.Lease);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobReceipt;"));
        Assert.Null(await queue.CheckLeaseAsync(claim.JobId, claim.Lease, OtherSid, renew: true, default));
        Assert.NotNull(await queue.CheckLeaseAsync(claim.JobId, claim.Lease, Sid, renew: true, default));

        var plan = await workflow.PlanScanAsync(claim.JobId, claim.Lease, Sid, default);
        Assert.NotNull(plan);
        var report = new EncScanResult(claim.Lease, []);
        Assert.Null(await workflow.AcceptScanAsync(claim.JobId, OtherSid, report, default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE job_name IS NULL OR job_name NOT LIKE 'Capability:%';"));
        var receipt = await workflow.AcceptScanAsync(claim.JobId, Sid, report, default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await workflow.AcceptScanAsync(claim.JobId, Sid, report, default));
        Assert.Equal(plan.ThroughUtc, await db.QueryAsync<DateTime>("SELECT last_successful_run_utc FROM dbo.JobRunState WHERE job_name = 'DetectENCChanges';"));
        Assert.Equal(claim.JobId, await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, trigger, default));
    }

    /// <summary>An expired or cancelled attempt cannot advance a scan checkpoint.</summary>
    [DpcSqlFact]
    public async Task LeaseExpiryAndCancellationFenceOldReceipts() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var workflow = CreateWorkflow(queue);
        var id = await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default);
        var claim = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        var plan = await workflow.PlanScanAsync(id, claim.Lease, Sid, default);
        await db.ExecuteAsync("""
            UPDATE dbo.Job SET lease_expires_at_utc = DATEADD(second, -1, SYSUTCDATETIME()) WHERE job_id = @Id;
            """, new { Id = id });
        Assert.Null(await workflow.AcceptScanAsync(id, Sid, new(claim.Lease, []), default));
        Assert.Null(await queue.ClaimAsync(Request(), OtherSid, default));
        await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc = SYSUTCDATETIME() WHERE job_id = @Id;", new { Id = id });
        var retry = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), OtherSid, default));
        Assert.Equal(id, retry.JobId);
        Assert.NotEqual(claim.Lease.LeaseId, retry.Lease.LeaseId);
        var retryPlan = await workflow.PlanScanAsync(id, retry.Lease, OtherSid, default);
        Assert.Equal(plan?.ThroughUtc, retryPlan?.ThroughUtc);
        Assert.True(await queue.CancelAsync(id, default));
        Assert.Null(await workflow.AcceptScanAsync(id, OtherSid, new(retry.Lease, []), default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE job_name IS NULL OR job_name NOT LIKE 'Capability:%';"));
    }

    /// <summary>A previously persisted ENC member hold must still fence detector work until an administrator resolves it.</summary>
    [DpcSqlFact]
    public async Task PreviouslyHeldSourceReplaysAfterAdministrativeCleanup() {
        const string datasetName = "101DK005ESBJG";
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var workflow = new ScheduledEncWorkflow(queue, new EmptyCatalogue(datasetName),
            new ConfigurationBuilder().Build(), TimeProvider.System);
        var track = await db.Workflows.GetOrCreateTrackAsync(datasetName, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 0, 0);
        Assert.False(await db.Workflows.SetManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        await db.ExecuteAsync("INSERT INTO dbo.ProductExportTrackFreezeHold (product_export_track_id, frozen_at_utc, frozen_by) VALUES (@Id, SYSUTCDATETIME(), 'test');", new { track.Id });

        var firstId = await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default);
        var first = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        var firstPlan = Assert.IsType<EncScanPlan>(await workflow.PlanScanAsync(firstId, first.Lease, Sid, default));
        var changed = new EncFeatureChange(Guid.NewGuid().ToString("D"), "DepthArea", firstPlan.ThroughUtc, false, true, ["depthRangeMinimumValue"]);
        var source = new EncSourceChange(datasetName, firstPlan.AfterUtc, [], [changed]);
        Assert.NotNull(await workflow.AcceptScanAsync(firstId, Sid, new(first.Lease, [source]), default));
        Assert.Equal(ProductState.Idle, (await db.Workflows.GetTrackAsync(datasetName, ProductSpecification.S101))!.State);
        Assert.DoesNotContain(await queue.ListAsync(true, default), job => job.JobType == ScheduledJobType.ExportDataset);
        Assert.False(await db.Workflows.ClearManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        await db.ExecuteAsync("DELETE FROM dbo.ProductExportTrackFreezeHold WHERE product_export_track_id = @Id;", new { track.Id });

        var secondId = await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default);
        var second = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        var secondPlan = Assert.IsType<EncScanPlan>(await workflow.PlanScanAsync(secondId, second.Lease, Sid, default));
        Assert.Equal(firstPlan.AfterUtc, Assert.Single(secondPlan.Replay, window => window.DatasetName == datasetName).AfterUtc);
        Assert.NotNull(await workflow.AcceptScanAsync(secondId, Sid, new(second.Lease, [source]), default));
        var queued = Assert.Single(await queue.ListAsync(true, default), job => job.JobType == ScheduledJobType.ExportDataset);
        Assert.Equal(ProductState.ChangesDetected, (await db.Workflows.GetTrackAsync(datasetName, ProductSpecification.S101))!.State);
        Assert.Equal(queued.JobId, await workflow.QueueExportAsync(datasetName, manual: false, default));
        var export = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportDataset), Sid, default));
        Assert.NotNull(await workflow.ReadSnapshotAsync(export.JobId, export.Lease, Sid, default));
        Assert.False(await db.Workflows.SetManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        Assert.NotNull(await workflow.ReadSnapshotAsync(export.JobId, export.Lease, Sid, default));
        Assert.Equal(ScheduledJobState.Failed, (await queue.FailAsync(export.JobId, export.Lease, Sid, JobFailureCode.InvalidSource, default))!.State);
        var replayId = await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default);
        var replay = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        Assert.NotNull(await workflow.PlanScanAsync(replayId, replay.Lease, Sid, default));
        Assert.NotNull(await workflow.AcceptScanAsync(replayId, Sid, new(replay.Lease, [source]), default));
        Assert.DoesNotContain(await queue.ListAsync(true, default), j => j.JobType == ScheduledJobType.ExportDataset);
        Assert.NotNull(await workflow.QueueExportAsync(datasetName, false, default, inspectOnly: true));
        Assert.NotNull(await workflow.QueueExportAsync(datasetName, false, default));
    }

    /// <summary>Independent API instances race for a single expired attempt after worker shutdown.</summary>
    [DpcSqlTheory]
    [InlineData(false, 3, ScheduledJobState.Pending)]
    [InlineData(false, 1, ScheduledJobState.Failed)]
    [InlineData(true, 3, ScheduledJobState.Cancelled)]
    public async Task RestartRecoversExactlyOnceWithoutClaims(bool cancel, int budget, ScheduledJobState expected) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var id = await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default);
        await db.ExecuteAsync("UPDATE dbo.Job SET max_attempts=@Budget, available_at_utc=DATEADD(minute,-6,SYSUTCDATETIME()) WHERE job_id=@Id;", new { Budget = budget, Id = id });
        var pending = Assert.IsType<ScheduledJobStatus>(await queue.GetAsync(id, default));
        Assert.True(pending.LongPending);
        Assert.Equal("NotRecentlyObserved", pending.CapabilityObservation);
        var claim = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        if (cancel) Assert.True(await queue.CancelAsync(id, default));
        await db.ExecuteAsync("UPDATE dbo.Job SET lease_expires_at_utc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE job_id=@Id;", new { Id = id });
        Assert.True((await queue.GetAsync(id, default))!.LeaseExpired);
        var competing = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => db.CreateScheduledJobs().RecoverExpiredAsync(default)));
        Assert.Equal(1, competing.Sum());
        var status = Assert.IsType<ScheduledJobStatus>(await queue.GetAsync(id, default));
        Assert.Equal(expected, status.State);
        Assert.Equal(expected == ScheduledJobState.Pending, status.AwaitingRetry);
        Assert.Equal(expected == ScheduledJobState.Failed, status.AttemptsExhausted);
        Assert.Equal(claim.Lease.OperationId, status.OperationId);
        Assert.Null(await queue.FailAsync(id, claim.Lease, Sid, JobFailureCode.ExecutionFailed, default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobReceipt WHERE lease_id=@LeaseId AND receipt_kind=3;", claim.Lease));
    }

    /// <summary>Fresh authoritative advances retain pending evidence and cannot change a protected track.</summary>
    [DpcSqlTheory]
    [InlineData(ProductSpecification.S101, 4, 0)]
    [InlineData(ProductSpecification.S57, 3, 5)]
    [InlineData(ProductSpecification.S102, 4, 0)]
    public async Task ReconcilePendingBaseOnce(ProductSpecification specification, int edition, int update) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var name = specification switch { ProductSpecification.S101 => "101DK005ESBJG", ProductSpecification.S57 => "DK5ESBJG", _ => "102DK00TEST" };
        var engine = specification == ProductSpecification.S102 ? ExportEngineKind.Hdf5 : ExportEngineKind.IsoIec8211;
        var track = await db.Workflows.GetOrCreateTrackAsync(name, specification, engine, 3, 0);
        await db.ExecuteAsync("""
            UPDATE dbo.ProductExportTrack SET state=8, candidate_previous_state=1 WHERE product_export_track_id=@Id;
            INSERT dbo.JobRunState(source_dataset_name,scan_from_utc,observed_through_utc)
            VALUES(@Name, DATEADD(minute,-1,SYSUTCDATETIME()), SYSUTCDATETIME());
            """, new { track.Id, Name = name });
        var catalogue = new EmptyCatalogue(name, edition, update);
        await queue.ReconcileVersionsAsync(catalogue, default);
        await queue.ReconcileVersionsAsync(catalogue, default);
        var current = (await db.Workflows.GetTrackAsync(name, specification))!;
        Assert.Equal((edition, update, ProductState.ChangesDetected), (current.PublishedEdition, current.PublishedUpdate, current.State));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE error_code='S128_BASE_RECONCILED';"));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE observed_through_utc IS NOT NULL;"));
        await db.ExecuteAsync("UPDATE dbo.ProductExportTrack SET state=12,candidate_edition=@Edition,candidate_update=0 WHERE product_export_track_id=@Id;", new { track.Id, Edition = edition + 1 });
        await queue.ReconcileVersionsAsync(new EmptyCatalogue(name, edition + 1, 0), default);
        Assert.Equal(edition, (await db.Workflows.GetTrackAsync(name, specification))!.PublishedEdition);
    }

    /// <summary>Both ENC shapes can reserve new editions after external base changes, with immutable compiler retries.</summary>
    [DpcSqlTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReconciledMembersReserveAndRetryWithoutRebuilding(bool paired) {
        const string source = "101DK005ESBJG";
        const string mapped = "DK5ESBJG";
        await using var db = await DpcSqlDatabase.CreateAsync();
        var jobs = db.CreateScheduledJobs();
        await db.Workflows.GetOrCreateTrackAsync(source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 2, 0);
        if (paired) await db.Workflows.GetOrCreateTrackAsync(mapped, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 3, 0);
        await jobs.ReconcileVersionsAsync(new EmptyCatalogue(source, 3, 2, paired ? mapped : null), default);
        var now = DateTime.UtcNow;
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = source, S57DatasetName = paired ? mapped : null,
            ScanFromUtc = now.AddHours(-1), DetectedAtUtc = now, BuiltAtUtc = now, DatasetYaml = "reserved", SummaryYaml = "summary" };
        Assert.True(await db.Packages.TryCreateScheduledAsync(package, new(new(3, 2, 4), new(3, 2, 4), 2), default));
        var first = Assert.IsType<ClaimedJob>(await jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportDataset), Sid, default));
        if (paired) Assert.NotNull(await jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportDataset), OtherSid, default));
        Assert.Equal(ScheduledJobState.Pending, (await jobs.FailAsync(first.JobId, first.Lease, Sid, JobFailureCode.CompilerUnavailable, default))!.State);
        await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc=SYSUTCDATETIME() WHERE job_id=@JobId;", new { first.JobId });
        var next = Assert.IsType<ClaimedJob>(await jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportDataset), Sid, default));
        Assert.Equal(first.EncMember, next.EncMember);
        Assert.Equal(first.Lease.OperationId, next.Lease.OperationId);
        Assert.NotEqual(first.Lease.LeaseId, next.Lease.LeaseId);
        Assert.Equal(4, next.EncMember!.Edition);
        Assert.Equal(ScheduledJobState.Failed, (await jobs.FailAsync(next.JobId, next.Lease, Sid, JobFailureCode.TransferInterrupted, default))!.State);
    }

    private static ClaimJobRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.DetectENCChanges);

    private static ScheduledEncWorkflow CreateWorkflow(ScheduledJobRepository queue) =>
        new(queue, new EmptyCatalogue(), new ConfigurationBuilder().Build(), TimeProvider.System);

    private sealed class EmptyCatalogue(string? sourceName = null, int edition = 0, int update = 0, string? mapped = null) : IS128Catalogue
    {
        public ElectronicProduct? ElectronicProduct(string name, string? specification = null) =>
            sourceName == name && specification == "S101" ? new ElectronicProduct {
                datasetName = name, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-101" }
            } : null;
        public ElectronicProduct? ResolveExportProduct(string name) => throw new NotSupportedException();
        public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification) => throw new NotSupportedException();
        public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) =>
            Task.FromResult<ElectronicProductVersion?>(datasetName == sourceName || datasetName == mapped ? new(datasetName, edition, update) : null);
        public bool IsAvailable => true;
        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadFreshMappedEncVersionsAsync(string source, CancellationToken token) =>
            ReadMappedEncVersionsAsync(source, token);

        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token) =>
            Task.FromResult<(ElectronicProductVersion?, ElectronicProductVersion?)>((sourceName == source ? new(source, 0, 0) : null, null));
        public Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token) => throw new NotSupportedException();
        public Task<string?> GetDatasetBoundary(string datasetName, string specification, CancellationToken token) => throw new NotSupportedException();
        public IEnumerator<string> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
