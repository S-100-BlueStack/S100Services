using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises the shared SQL lease, checkpoint and producer receipt with an isolated catalogue observation.</summary>
public sealed class BathymetricWorkflowSqlTests
{
    private const string Dataset = "102DK00TEST";
    private const string Sid = "S-1-5-21-1-2-3-1001";

    /// <summary>Persists an exact validated candidate only after a leased scan and producer have committed their receipts.</summary>
    [DpcSqlFact]
    public async Task ScanAndProducerReceiptsCommitOnce() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var catalogue = new TestCatalogue();
        var surfaces = new BathymetricSurfaceService(catalogue, db.ConnectionFactory, null!);
        var workflow = new ScheduledBathymetricWorkflow(queue, surfaces, catalogue, validation: new TestBathymetricValidationVerifier());
        Assert.Null(await workflow.QueueExportAsync(Dataset, manual: false, default));
        var scanType = ScheduledJobType.DetectBathymetricSurfaceChanges;
        var exportType = ScheduledJobType.ExportBathymetricSurface;
        var baseline = await EstablishBaselineAsync(queue, workflow);

        var scanId = await queue.EnqueueDetectionAsync(scanType, Guid.NewGuid(), default);
        var scan = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), scanType), Sid, default));
        Assert.Equal(scanId, scan.JobId);
        var scanPlan = Assert.IsType<BathymetricScanPlan>(await workflow.PlanScanAsync(scanId, scan.Lease, Sid, default));
        Assert.Equal(baseline, scanPlan.AfterUtc);
        Assert.Null(await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, ["unknown"], default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE job_name IS NULL OR job_name NOT LIKE 'Capability:%';"));
        var receipt = await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, [Dataset], default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, [Dataset], default));
        Assert.Null(await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, [], default));
        Assert.Equal(scanPlan.ThroughUtc.UtcDateTime,
            await db.QueryAsync<DateTime>("SELECT last_successful_run_utc FROM dbo.JobRunState WHERE job_name = 'DetectBathymetricSurfaceChanges';"));

        Assert.Equal(ProductState.ChangesDetected, (await db.Workflows.GetTrackAsync(Dataset, ProductSpecification.S102))!.State);
        var admitted = await workflow.QueueExportAsync(Dataset, manual: false, default);
        Assert.NotNull(admitted);
        var export = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), exportType), Sid, default));
        Assert.Equal(admitted, export.JobId);
        var plan = Assert.IsType<BathymetricExportPlan>(await workflow.GetExportPlanAsync(export.JobId, export.Lease, Sid, default));
        Assert.Equal(new BathymetricExportPlan(Dataset, 2, 3, scanPlan.ThroughUtc), plan);
        using var wrong = ExchangeSet(4);
        Assert.Null(await workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, true, Files(wrong), default));
        using var valid = ExchangeSet(3);
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, true,
            new FormFileCollection { new FormFile(valid, 0, valid.Length, "exchangeSet", "exchange.zip") }, default));
        await Assert.ThrowsAsync<BathymetricValidationUnavailableException>(() => new ScheduledBathymetricWorkflow(queue, surfaces, catalogue)
            .CompleteExportAsync(export.JobId, export.Lease, Sid, true, Files(valid), default));
        var completed = await workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, true, Files(valid), default);
        Assert.Equal(ScheduledJobState.Succeeded, completed?.State);
        Assert.Equal(completed, await workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, true, Files(valid), default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductRevision;"));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductArtifact WHERE artifact_kind = 'ExchangeSet';"));
        Assert.Equal(ProductState.ReadyForDistribution, (await db.Workflows.GetTrackAsync(Dataset, ProductSpecification.S102))!.State);
        Assert.Null(await workflow.QueueExportAsync(Dataset, manual: false, default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE job_name LIKE 'DetectBathymetricSurfaceChanges/%';"));
    }

    /// <summary>Initial production is explicit; a failed observation remains retryable without changing the source.</summary>
    [DpcSqlFact]
    public async Task InitialProductionAndExplicitRetryRetainTheSameObservation() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var catalogue = new TestCatalogue { Edition = 0 };
        var workflow = new ScheduledBathymetricWorkflow(queue, new BathymetricSurfaceService(catalogue, db.ConnectionFactory, null!), catalogue);
        Assert.Null(await workflow.QueueExportAsync(Dataset, false, default));
        var baseline = await EstablishBaselineAsync(queue, workflow);
        Assert.DoesNotContain(await queue.ListAsync(true, default), job => job.JobType == ScheduledJobType.ExportBathymetricSurface);
        Assert.NotNull(await workflow.QueueExportAsync(Dataset, false, default));
        var export = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportBathymetricSurface), Sid, default));
        var plan = await workflow.GetExportPlanAsync(export.JobId, export.Lease, Sid, default);
        Assert.Equal(new BathymetricExportPlan(Dataset, 0, 1, baseline), plan);
        Assert.NotNull(await workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, false, new FormFileCollection(), default));
        Assert.Equal(ProductState.Error, (await db.Workflows.GetTrackAsync(Dataset, ProductSpecification.S102))!.State);
        var scanType = ScheduledJobType.DetectBathymetricSurfaceChanges;
        var scanId = await queue.EnqueueDetectionAsync(scanType, Guid.NewGuid(), default);
        var scan = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), scanType), Sid, default));
        Assert.NotNull(await workflow.PlanScanAsync(scanId, scan.Lease, Sid, default));
        Assert.NotNull(await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, [], default));
        Assert.DoesNotContain(await queue.ListAsync(true, default), job => job.JobType == ScheduledJobType.ExportBathymetricSurface);
        Assert.NotNull(await workflow.QueueExportAsync(Dataset, false, default));
        var retry = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportBathymetricSurface), Sid, default));
        Assert.NotEqual(export.JobId, retry.JobId);
        Assert.Equal(plan, await workflow.GetExportPlanAsync(retry.JobId, retry.Lease, Sid, default));
    }

    /// <summary>A hold leaves detector evidence pending without blocking the global scan watermark.</summary>
    [DpcSqlFact]
    public async Task HeldDatasetQueuesAfterReleaseWithoutNewChanges() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var catalogue = new TestCatalogue();
        var workflow = new ScheduledBathymetricWorkflow(queue, new BathymetricSurfaceService(catalogue, db.ConnectionFactory, null!), catalogue);
        var track = await db.Workflows.GetOrCreateTrackAsync(Dataset, ProductSpecification.S102, ExportEngineKind.Hdf5, 2, 0);
        Assert.True(await db.Workflows.SetManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        const ScheduledJobType scanType = ScheduledJobType.DetectBathymetricSurfaceChanges;
        await EstablishBaselineAsync(queue, workflow);

        var firstId = await queue.EnqueueDetectionAsync(scanType, Guid.NewGuid(), default);
        var first = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), scanType), Sid, default));
        var firstPlan = Assert.IsType<BathymetricScanPlan>(await workflow.PlanScanAsync(firstId, first.Lease, Sid, default));
        Assert.NotNull(await workflow.AcceptScanAsync(firstId, first.Lease, Sid, [Dataset], default));
        Assert.Null(await workflow.QueueExportAsync(Dataset, manual: false, default));
        Assert.DoesNotContain(await queue.ListAsync(true, default), job => job.JobType == ScheduledJobType.ExportBathymetricSurface);

        Assert.True(await db.Workflows.ClearManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        var secondId = await queue.EnqueueDetectionAsync(scanType, Guid.NewGuid(), default);
        var second = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), scanType), Sid, default));
        var secondPlan = Assert.IsType<BathymetricScanPlan>(await workflow.PlanScanAsync(secondId, second.Lease, Sid, default));
        Assert.Equal(firstPlan.ThroughUtc, secondPlan.AfterUtc);
        Assert.NotNull(await workflow.AcceptScanAsync(secondId, second.Lease, Sid, [], default));
        var producer = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ExportBathymetricSurface), Sid, default));
        var producerPlan = Assert.IsType<BathymetricExportPlan>(await workflow.GetExportPlanAsync(producer.JobId, producer.Lease, Sid, default));
        Assert.Equal(firstPlan.ThroughUtc, producerPlan.ThroughUtc);
    }

    /// <summary>Verifies that a first observation can establish a cutoff but cannot queue unchanged surfaces.</summary>
    private static async Task<DateTimeOffset> EstablishBaselineAsync(ScheduledJobRepository queue, ScheduledBathymetricWorkflow workflow) {
        const ScheduledJobType scanType = ScheduledJobType.DetectBathymetricSurfaceChanges;
        var id = await queue.EnqueueDetectionAsync(scanType, Guid.NewGuid(), default);
        var scan = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), scanType), Sid, default));
        var plan = Assert.IsType<BathymetricScanPlan>(await workflow.PlanScanAsync(id, scan.Lease, Sid, default));
        Assert.Null(plan.AfterUtc);
        Assert.Null(await workflow.AcceptScanAsync(id, scan.Lease, Sid, [Dataset], default));
        Assert.NotNull(await workflow.AcceptScanAsync(id, scan.Lease, Sid, [], default));
        return plan.ThroughUtc;
    }

    /// <summary>Constructs the minimal signed-layout fixture for one declared S-102 edition.</summary>
    internal static MemoryStream ExchangeSet(int edition) {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)) {
            Add("S100_ROOT/CATALOG.XML", $"<catalogue><S100_DatasetDiscoveryMetadata><fileName>{Dataset}.H5</fileName><editionNumber>{edition}</editionNumber></S100_DatasetDiscoveryMetadata></catalogue>");
            Add("S100_ROOT/CATALOG.SIGN", "test signature");
            Add($"S100_ROOT/S-102/DATASET_FILES/{Dataset}.H5", "test dataset");

            void Add(string name, string content) {
                using var output = new StreamWriter(zip.CreateEntry(name).Open());
                output.Write(content);
            }
        }
        stream.Position = 0;
        return stream;
    }

    /// <summary>Creates a producer multipart file backed by the local fixture.</summary>
    private static FormFileCollection Files(MemoryStream zip) {
        var report = new MemoryStream(TestBathymetricValidationVerifier.Report(zip.ToArray()));
        return [new FormFile(zip, 0, zip.Length, "exchangeSet", "exchange.zip"),
            new FormFile(report, 0, report.Length, "validationReport", "validation.vld")];
    }

    private sealed class TestCatalogue : IS128Catalogue
    {
        public bool IsAvailable => true;
        public int Edition { get; set; } = 2;
        public ElectronicProduct? ElectronicProduct(string name, string? specification = null) =>
            specification == "S102" && name == Dataset ? new ElectronicProduct { datasetName = Dataset, editionNumber = Edition, updateNumber = 0 } : null;
        public ElectronicProduct? ResolveExportProduct(string name) => ElectronicProduct(name, "S102");
        public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification) => [];
        public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) =>
            Task.FromResult<ElectronicProductVersion?>(ElectronicProduct(datasetName, specification) is null ? null : new(Dataset, Edition, 0));
        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadFreshMappedEncVersionsAsync(string source, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token = default) => throw new NotSupportedException();
        public Task<string?> GetDatasetBoundary(string datasetName, string specification, CancellationToken token = default) => throw new NotSupportedException();
        public IEnumerator<string> GetEnumerator() => Enumerable.Repeat(Dataset, 1).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
