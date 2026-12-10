using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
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
        var workflow = new ScheduledBathymetricWorkflow(queue, surfaces, catalogue);
        var scanType = ScheduledJobType.DetectBathymetricSurfaceChanges;
        var exportType = ScheduledJobType.ExportBathymetricSurface;

        var scanId = await queue.EnqueueDetectionAsync(scanType, Guid.NewGuid(), default);
        var scan = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), scanType), Sid, default));
        Assert.Equal(scanId, scan.JobId);
        var scanPlan = Assert.IsType<BathymetricScanPlan>(await workflow.PlanScanAsync(scanId, scan.Lease, Sid, default));
        Assert.Null(scanPlan.AfterUtc);
        Assert.Null(await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, ["unknown"], default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState;"));
        var receipt = await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, [Dataset], default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, [Dataset], default));
        Assert.Null(await workflow.AcceptScanAsync(scanId, scan.Lease, Sid, [], default));
        Assert.Equal(scanPlan.ThroughUtc.UtcDateTime,
            await db.QueryAsync<DateTime>("SELECT last_successful_run_utc FROM dbo.JobRunState WHERE job_name = 'DetectBathymetricSurfaceChanges';"));

        var export = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), exportType), Sid, default));
        var plan = Assert.IsType<BathymetricExportPlan>(await workflow.GetExportPlanAsync(export.JobId, export.Lease, Sid, default));
        Assert.Equal(new BathymetricExportPlan(Dataset, 2, 3, scanPlan.ThroughUtc), plan);
        using var wrong = ExchangeSet(4);
        Assert.Null(await workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, true, Files(wrong), default));
        using var valid = ExchangeSet(3);
        var completed = await workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, true, Files(valid), default);
        Assert.Equal(ScheduledJobState.Succeeded, completed?.State);
        Assert.Equal(completed, await workflow.CompleteExportAsync(export.JobId, export.Lease, Sid, true, Files(valid), default));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductRevision;"));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductArtifact WHERE artifact_kind = 'ExchangeSet';"));
        Assert.Equal(11, await db.QueryAsync<int>("SELECT state FROM dbo.ProductExportTrack WHERE product_specification = 'S102';"));
    }

    /// <summary>Constructs the minimal signed-layout fixture for one declared S-102 edition.</summary>
    private static MemoryStream ExchangeSet(int edition) {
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
    private static FormFileCollection Files(MemoryStream zip) =>
        [new FormFile(zip, 0, zip.Length, "exchangeSet", "exchange.zip")];

    private sealed class TestCatalogue : IS128Catalogue
    {
        public bool IsAvailable => true;
        public ElectronicProduct? ElectronicProduct(string name, string? specification = null) =>
            specification == "S102" && name == Dataset ? new ElectronicProduct { datasetName = Dataset, editionNumber = 2 } : null;
        public ElectronicProduct? ResolveExportProduct(string name) => ElectronicProduct(name, "S102");
        public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification) => [];
        public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) =>
            Task.FromResult<ElectronicProductVersion?>(ElectronicProduct(datasetName, specification) is null ? null : new(Dataset, 2, 0));
        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadFreshMappedEncVersionsAsync(string source, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token = default) => throw new NotSupportedException();
        public Task<string> GetDatasetBoundary(string datasetName, CancellationToken token = default) => throw new NotSupportedException();
        public IEnumerator<string> GetEnumerator() => Enumerable.Repeat(Dataset, 1).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
