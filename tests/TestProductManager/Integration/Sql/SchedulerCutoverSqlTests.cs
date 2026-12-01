using System.Reflection;
using System.Security.Cryptography;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.ValidationEmail;
using ProductCatalogueAPI.Services.ValidationEmail.Providers.IcEnc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises the fresh job-host flow at its API-owned transaction boundaries.</summary>
public sealed class SchedulerCutoverSqlTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string OtherSid = "S-1-5-21-1-2-3-1002";
    private const string Source = "101DK001";
    private const string Mapped = "DK001";
    private const string Bathymetric = "DKB001";

    /// <summary>A lost receipt is replayable, another SID cannot write, and a newer scan is retained while a snapshot is active.</summary>
    [DpcSqlFact]
    public async Task ScanAndSnapshotCommitWithExactOwnershipAndPreserveNewerReplay() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var clock = TimeProvider.System;
        var workflow = new ScheduledEncWorkflow(queue, CatalogueProxy.Create(), Options.Create(new ScheduledJobOptions()),
            new ConfigurationBuilder().Build(), clock);
        await db.Workflows.SetSuccessfulRunUtcAsync(ScheduledEncWorkflow.Checkpoint, clock.GetUtcNow().UtcDateTime.AddHours(-2));

        var scan = await ClaimAsync(queue, ScheduledJobType.DetectEncChanges);
        var plan = Assert.IsType<EncScanPlan>(await workflow.PlanScanAsync(scan.JobId, scan.Lease, Sid, default));
        var changed = new EncFeatureChange(Guid.NewGuid().ToString("D"), "DepthArea", plan.ThroughUtc.AddMinutes(-1), false, true, ["attributes.depth"]);
        var result = new EncScanResult(scan.Lease, [new(Source, plan.AfterUtc, [], [changed])]);
        Assert.Null(await workflow.AcceptScanAsync(scan.JobId, OtherSid, result, default));
        var receipt = await workflow.AcceptScanAsync(scan.JobId, Sid, result, default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await workflow.AcceptScanAsync(scan.JobId, Sid, result, default));
        Assert.Null(await workflow.AcceptScanAsync(scan.JobId, Sid, result with { Sources = [] }, default));

        var snapshot = await ClaimAsync(queue, ScheduledJobType.BuildEncSnapshot);
        var reserved = Assert.IsType<EncSnapshotPlan>(await workflow.ReadSnapshotAsync(snapshot.JobId, snapshot.Lease, Sid, default));
        Assert.Equal(4, reserved.Edition);
        Assert.Equal(changed.FeatureId, Assert.Single(reserved.RequiredFeatures));
        Assert.Null(await workflow.ReadSnapshotAsync(snapshot.JobId, snapshot.Lease, OtherSid, default));

        // A later poll can account for an edit while the earlier snapshot claim is in flight.
        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob SET created_at_utc = DATEADD(second, -65, created_at_utc) WHERE job_id = @JobId;
            """, scan);
        var later = await ClaimAsync(queue, ScheduledJobType.DetectEncChanges);
        var laterPlan = Assert.IsType<EncScanPlan>(await workflow.PlanScanAsync(later.JobId, later.Lease, Sid, default));
        var laterReplay = Assert.Single(laterPlan.Replay);
        var newer = changed with { FeatureId = Guid.NewGuid().ToString("D"), EditedAtUtc = laterPlan.ThroughUtc };
        Assert.Equal(ScheduledJobState.Succeeded, (await workflow.AcceptScanAsync(later.JobId, Sid,
            new(later.Lease, [new(Source, laterReplay.AfterUtc, [], [changed, newer])]), default))?.State);

        var snapshotResult = new EncSnapshotResult(snapshot.Lease, "CellName: 101DK001.000", [changed.FeatureId], []);
        Assert.Null(await workflow.AcceptSnapshotAsync(snapshot.JobId, OtherSid, snapshotResult, default));
        Assert.Equal(ScheduledJobState.Succeeded, (await workflow.AcceptSnapshotAsync(snapshot.JobId, Sid, snapshotResult, default))?.State);
        Assert.Equal(2, (await queue.ListAsync(true, default, snapshot.JobId)).Count);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.EncPackageReplay WHERE source_dataset_name = @Source;", new { Source }));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE state = @State;", new { State = ProductState.Exporting }));
    }

    /// <summary>A bathymetric result and its exact checkpoint share the same transaction.</summary>
    [DpcSqlFact]
    public async Task BathymetricResultReservesTheExactExportAndRejectsChangedReplay() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var scan = await ClaimAsync(queue, ScheduledJobType.DetectBathymetricChanges);
        var result = new BathymetricScanResult(scan.Lease, scan.BathymetricScan!, [Bathymetric]);
        (string, int, int)[] observed = [(Bathymetric, 5, 1)];
        Assert.Null(await queue.SubmitBathymetricScanAsync(scan.JobId, OtherSid, result, observed, default));
        Assert.Equal(ScheduledJobState.Succeeded,
            (await queue.SubmitBathymetricScanAsync(scan.JobId, Sid, result, observed, default))?.State);
        Assert.Null(await queue.SubmitBathymetricScanAsync(scan.JobId, Sid, result with { DatasetNames = [] }, [], default));
        Assert.Equal(scan.Lease.OperationId, await db.QueryAsync<Guid>("SELECT external_operation_id FROM dbo.ProductRevision;"));
        Assert.Equal(6, await db.QueryAsync<int>("SELECT edition_number FROM dbo.ProductRevision;"));
        Assert.Equal(scan.BathymetricScan!.ThroughUtc.UtcDateTime,
            await db.QueryAsync<DateTime>("SELECT last_successful_run_utc FROM dbo.JobRunState;"));
    }

    /// <summary>A live handoff cannot be prepared twice and only its current lease can stream or report the result.</summary>
    [DpcSqlFact]
    public async Task PublicationUsesOneDurableHandoffAndAReplayableExactReceipt() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var exports = db.CreateExternalExports();
        var catalogue = CatalogueProxy.Create();
        var source = new BathymetricSurfaceService(catalogue, exports);
        var publication = new ScheduledPublication(queue, catalogue, db.Workflows,
            new FixedOptions<SendToIcEncOptions>(new()), new FixedOptions<BathymetricSurfaceDeliveryOptions>(new() {
                Mode = SendToIcEncMode.Live, OperatorKey = "fixture"
            }), source, new IcEncResponseGenerator(), Options.Create(new ValidationEmailOptions()),
            new EncCatalogueVersionFence(queue, catalogue), TimeProvider.System);

        var exportId = Guid.NewGuid();
        var reserved = Assert.Single((await exports.StartAsync([(Bathymetric, 5, 1)], exportId,
            ProductSpecification.S102, ExportEngineKind.Hdf5, "producer", default))!);
        var bytes = "immutable exchange set"u8.ToArray();
        Assert.NotNull(await exports.CompleteAsync(Bathymetric, ProductSpecification.S102, exportId, 5, 1, true,
            reserved.Edition, bytes, null, "producer", default));

        var id = Assert.IsType<Guid>(await publication.QueueExternalAsync(Bathymetric, exportId, SendToIcEncMode.Live, default));
        Assert.Equal(id, await publication.QueueExternalAsync(Bathymetric, exportId, SendToIcEncMode.Live, default));
        var job = await ClaimAsync(queue, ScheduledJobType.PublishProduct);
        Assert.Equal(id, job.JobId);
        Assert.Null(await publication.PrepareAsync(id, job.Lease, OtherSid, default));
        var dispatch = Assert.IsType<PublicationDispatch>(await publication.PrepareAsync(id, job.Lease, Sid, default));
        var delivery = Assert.IsType<PublicationInput>(dispatch.Transfer);
        Assert.Null(await publication.PrepareAsync(id, job.Lease, Sid, default));

        using var output = new MemoryStream();
        Assert.True(await queue.StreamPublicationAsync(id, job.Lease, Sid, delivery.DeliveryId, async (stream, hash, length, token) => {
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), hash);
            Assert.Equal(bytes.LongLength, length);
            await stream.CopyToAsync(output, token);
        }, default));
        Assert.Equal(bytes, output.ToArray());
        var result = new PublicationResult(job.Lease, delivery.DeliveryId, false);
        Assert.Null(await publication.SubmitAsync(id, OtherSid, result, default));
        var receipt = await publication.SubmitAsync(id, Sid, result, default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await publication.SubmitAsync(id, Sid, result, default));
        Assert.Null(await publication.SubmitAsync(id, Sid, result with { Delivered = true }, default));
        Assert.Equal("Uncertain", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery;"));
    }

    /// <summary>Automatic publication is opt-in and admits a ready simulated pair at most once.</summary>
    [DpcSqlFact]
    public async Task AutomaticPublicationAdmissionIsLeaseScopedAndDeduplicated() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs(automaticSimulation: true);
        var catalogue = CatalogueProxy.Create();
        var publication = new ScheduledPublication(queue, catalogue, db.Workflows,
            new FixedOptions<SendToIcEncOptions>(new() { Mode = SendToIcEncMode.Simulation }),
            new FixedOptions<BathymetricSurfaceDeliveryOptions>(new()), new BathymetricSurfaceService(catalogue, db.CreateExternalExports()),
            new IcEncResponseGenerator(), Options.Create(new ValidationEmailOptions { Mode = ValidationEmailMode.Simulation }),
            new EncCatalogueVersionFence(queue, catalogue), TimeProvider.System);

        await db.Workflows.GetOrCreateTrackAsync(Source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 3, 5);
        await db.Workflows.GetOrCreateTrackAsync(Mapped, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 6, 2);
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = Source, S57DatasetName = Mapped,
            ScanFromUtc = DateTime.UtcNow.AddMinutes(-2), DetectedAtUtc = DateTime.UtcNow.AddMinutes(-1),
            DatasetYaml = "CellName: 101DK001.000", SummaryYaml = "fixture" };
        Assert.True(await db.CreateEncPackageRepository().TryCreateScheduledAsync(package,
            new(new(3, 5, 4), new(6, 2, 7), 2), default));
        await db.ExecuteAsync("UPDATE dbo.ProductExportTrack SET state = @Ready;", new { Ready = (int)ProductState.ReadyForDistribution });

        var disabled = db.CreateScheduledJobs();
        Assert.Null(await disabled.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.SchedulePublication), Sid, default));
        var tick = await ClaimAsync(queue, ScheduledJobType.SchedulePublication);
        Assert.Null(await publication.ScheduleSimulationAsync(tick.JobId, tick.Lease, OtherSid, default));
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.ScheduleSimulationAsync(tick.JobId, tick.Lease, Sid, default))?.State);
        Assert.Single((await queue.ListAsync(false, default)).Where(j => j.JobType == ScheduledJobType.PublishProduct));

        await db.ExecuteAsync("UPDATE dbo.ScheduledJob SET created_at_utc = DATEADD(second, -65, created_at_utc) WHERE job_id = @JobId;", tick);
        var next = await ClaimAsync(queue, ScheduledJobType.SchedulePublication);
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.ScheduleSimulationAsync(next.JobId, next.Lease, Sid, default))?.State);
        Assert.Single((await queue.ListAsync(false, default)).Where(j => j.JobType == ScheduledJobType.PublishProduct));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductIcEncDelivery;"));
    }

    private sealed class FixedOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private static async Task<ClaimedJob> ClaimAsync(ScheduledJobRepository queue, ScheduledJobType type) =>
        Assert.IsType<ClaimedJob>(await (ScheduledJobRepository.IsDetection(type)
            ? queue.StartDetectionAsync(new(Guid.NewGuid(), Guid.NewGuid(), type), Sid, default)
            : queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), type), Sid, default)));

    public class CatalogueProxy : DispatchProxy
    {
        internal static IS128Catalogue Create() => Create<IS128Catalogue, CatalogueProxy>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch {
                nameof(IS128Catalogue.ReadMappedEncVersionsAsync) => Task.FromResult<(ElectronicProductVersion?, ElectronicProductVersion?)>(
                    (new(Source, 3, 5), new(Mapped, 6, 2))),
                nameof(IS128Catalogue.GetMappedElectronicProducts) => new List<S100FC.S128.FeatureTypes.ElectronicProduct> {
                    new() { datasetName = Mapped }
                },
                nameof(IS128Catalogue.ReadElectronicProductVersionAsync) => Task.FromResult<ElectronicProductVersion?>(
                    (args![1] as string) switch { "S101" => new(Source, 3, 5), "S102" => new(Bathymetric, 5, 1), _ => new(Mapped, 6, 2) }),
                _ => throw new NotSupportedException(targetMethod?.Name)
            };
    }
}
