using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Database;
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
        var workflow = CreateWorkflow(queue, db.ConnectionFactory);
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
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState;"));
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
        var workflow = CreateWorkflow(queue, db.ConnectionFactory);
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
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState;"));
    }

    /// <summary>A successful scan persists affected held datasets for replay after release.</summary>
    [DpcSqlFact]
    public async Task HeldSourceReplaysAfterReleaseWithoutNewEdits() {
        const string datasetName = "101DK005ESBJG";
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var workflow = new ScheduledEncWorkflow(queue, new EmptyCatalogue(datasetName),
            new ConfigurationBuilder().Build(), TimeProvider.System, db.ConnectionFactory);
        var track = await db.Workflows.GetOrCreateTrackAsync(datasetName, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 0, 0);
        Assert.True(await db.Workflows.SetManualFreezeAsync(track.Id, "test", DateTime.UtcNow));

        var firstId = await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default);
        var first = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        var firstPlan = Assert.IsType<EncScanPlan>(await workflow.PlanScanAsync(firstId, first.Lease, Sid, default));
        var changed = new EncFeatureChange(Guid.NewGuid().ToString("D"), "DepthArea", firstPlan.ThroughUtc, false, true, ["depthRangeMinimumValue"]);
        var source = new EncSourceChange(datasetName, firstPlan.AfterUtc, [], [changed]);
        Assert.True(await workflow.MarkChangesDetectedAsync([datasetName], ProductSpecification.S101, "test detector", default));
        Assert.Equal(ProductState.Idle, (await db.Workflows.GetTrackAsync(datasetName, ProductSpecification.S101))!.State);
        Assert.NotNull(await workflow.AcceptScanAsync(firstId, Sid, new(first.Lease, [source]), default));
        Assert.DoesNotContain(await queue.ListAsync(true, default), job => job.JobType == ScheduledJobType.ExportDataset);
        Assert.True(await db.Workflows.ClearManualFreezeAsync(track.Id, "test", DateTime.UtcNow));

        var secondId = await queue.EnqueueDetectionAsync(ScheduledJobType.DetectENCChanges, Guid.NewGuid(), default);
        var second = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        var secondPlan = Assert.IsType<EncScanPlan>(await workflow.PlanScanAsync(secondId, second.Lease, Sid, default));
        Assert.Equal(firstPlan.AfterUtc, Assert.Single(secondPlan.Replay, window => window.DatasetName == datasetName).AfterUtc);
        Assert.True(await workflow.MarkChangesDetectedAsync([datasetName], ProductSpecification.S101, "test detector", default));
        Assert.NotNull(await workflow.AcceptScanAsync(secondId, Sid, new(second.Lease, [source]), default));
        var queued = Assert.Single(await queue.ListAsync(true, default), job => job.JobType == ScheduledJobType.ExportDataset);
        Assert.Equal(ProductState.ChangesDetected, (await db.Workflows.GetTrackAsync(datasetName, ProductSpecification.S101))!.State);
        Assert.Equal(queued.JobId, await workflow.QueueExportAsync(datasetName, null, manual: false, default));
        var export = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportDataset), Sid, default));
        Assert.NotNull(await workflow.ReadSnapshotAsync(export.JobId, export.Lease, Sid, default));
        Assert.False(await db.Workflows.SetManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        Assert.NotNull(await workflow.ReadSnapshotAsync(export.JobId, export.Lease, Sid, default));
    }

    private static ClaimJobRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.DetectENCChanges);

    private static ScheduledEncWorkflow CreateWorkflow(ScheduledJobRepository queue, DbConnectionFactory connections) =>
        new(queue, new EmptyCatalogue(), new ConfigurationBuilder().Build(), TimeProvider.System, connections);

    private sealed class EmptyCatalogue(string? sourceName = null) : IS128Catalogue
    {
        public ElectronicProduct? ElectronicProduct(string name, string? specification = null) =>
            sourceName == name && specification == "S101" ? new ElectronicProduct {
                datasetName = name, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-101" }
            } : null;
        public ElectronicProduct? ResolveExportProduct(string name) => throw new NotSupportedException();
        public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification) => throw new NotSupportedException();
        public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) => throw new NotSupportedException();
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
