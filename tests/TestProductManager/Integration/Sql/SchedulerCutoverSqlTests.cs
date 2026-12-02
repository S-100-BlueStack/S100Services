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
    private const string Source = "101DK005ESBJG";
    private const string Mapped = "DK5ESBJG";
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

        var snapshotResult = new EncSnapshotResult(snapshot.Lease, "CellName: 101DK005ESBJG.000", [changed.FeatureId], []);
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
        var queue = db.CreateScheduledJobs(bathymetricProducer: true);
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

    /// <summary>Without a configured producer an affected batch cannot reserve or advance its source checkpoint.</summary>
    [DpcSqlFact]
    public async Task BathymetricScanDoesNotConsumeChangesWithoutAProducer() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var scan = await ClaimAsync(queue, ScheduledJobType.DetectBathymetricChanges);
        var result = new BathymetricScanResult(scan.Lease, scan.BathymetricScan!, [Bathymetric]);
        Assert.Null(await queue.SubmitBathymetricScanAsync(scan.JobId, Sid, result, [(Bathymetric, 5, 1)], default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductRevision;"));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState;"));
    }

    /// <summary>A lost paired dispatch cannot reserve again; verified absence permits only the missing member to retry.</summary>
    [DpcSqlFact]
    public async Task LivePairRetainsTheReceiptWhenTheSecondHandoffIsUncertain() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var catalogue = CatalogueProxy.Create();
        var publication = CreatePublication(db, queue, catalogue, SendToIcEncMode.Live);
        var (package, members) = await SeedReadyPairAsync(db);
        var id = await publication.QueuePairAsync(Source, package.Id, members, default, SendToIcEncMode.Live);
        Assert.Equal(id, await publication.QueuePairAsync(Source, package.Id, members, default, SendToIcEncMode.Live));
        var job = await ClaimAsync(queue, ScheduledJobType.PublishProduct);
        Assert.Null(await publication.PrepareAsync(id, job.Lease, OtherSid, default));
        var firstDispatch = Assert.IsType<PublicationDispatch>(await publication.PrepareAsync(id, job.Lease, Sid, default));
        Assert.Equal(2, firstDispatch.PairTransfers!.Length);
        Assert.Null(await publication.PrepareAsync(id, job.Lease, Sid, default));
        Assert.True(await publication.IsTransferCurrentAsync(id, job.Lease, Sid, default));
        var s101 = Assert.Single(firstDispatch.PairTransfers, member => member.Specification == "S101");
        var s57 = Assert.Single(firstDispatch.PairTransfers, member => member.Specification == "S57");
        Assert.True(await queue.StreamPublicationAsync(id, job.Lease, Sid, s101.DeliveryId, async (stream, hash, length, token) => {
            var bytes = ExchangeSet("S101", Source);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), hash);
            Assert.Equal(bytes.LongLength, length);
            using var output = new MemoryStream();
            await stream.CopyToAsync(output, token);
            Assert.Equal(bytes, output.ToArray());
        }, default));
        var confirmed = new PublicationResult(job.Lease, s101.DeliveryId, true);
        Assert.Null(await publication.SubmitAsync(id, OtherSid, confirmed, default));
        Assert.Equal(ScheduledJobState.Running, (await publication.SubmitAsync(id, Sid, confirmed, default))?.State);
        Assert.Equal(ScheduledJobState.Running, (await publication.SubmitAsync(id, Sid, confirmed, default))?.State);
        Assert.Null(await publication.FinishPairAsync(id, job.Lease, Sid, default));
        Assert.Equal(ScheduledJobState.Running, (await publication.SubmitAsync(id, Sid, new(job.Lease, s57.DeliveryId, false), default))?.State);
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.FinishPairAsync(id, job.Lease, Sid, default))?.State);

        var blockedId = await publication.QueuePairAsync(Source, package.Id, members, default, SendToIcEncMode.Live);
        var blocked = await ClaimAsync(queue, ScheduledJobType.PublishProduct);
        Assert.Equal(blockedId, blocked.JobId);
        Assert.Null(await publication.PrepareAsync(blockedId, blocked.Lease, Sid, default));
        Assert.True(await queue.CancelAsync(blockedId, default));
        await db.ExecuteAsync("UPDATE dbo.ScheduledJob SET lease_expires_at_utc = DATEADD(second, -1, SYSUTCDATETIME()) WHERE job_id = @Id;", new { Id = blockedId });
        Assert.True(await queue.IsTerminalPublicationAsync(blockedId, default));
        Assert.True(await db.CreateDeliveryRepository().ReconcileAsync(s57.DeliveryId, false, "operator", DateTime.UtcNow, default));
        var retryId = await publication.QueuePairAsync(Source, package.Id, members, default, SendToIcEncMode.Live);
        var retry = await ClaimAsync(queue, ScheduledJobType.PublishProduct);
        var dispatch = Assert.IsType<PublicationDispatch>(await publication.PrepareAsync(retryId, retry.Lease, Sid, default));
        var replacement = Assert.Single(dispatch.PairTransfers!);
        Assert.Equal("S57", replacement.Specification);
        Assert.NotEqual(s57.DeliveryId, replacement.DeliveryId);
        Assert.Equal("Delivered", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery WHERE delivery_id = @Id;", new { Id = s101.DeliveryId }));
    }

    /// <summary>Paired simulation queues exact mailbox evidence atomically and never opens a provider handoff.</summary>
    [DpcSqlFact]
    public async Task SimulatedPairPersistsTwoBoundMessagesUnderOneLease() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var publication = CreatePublication(db, queue, CatalogueProxy.Create(), SendToIcEncMode.Simulation);
        var (package, members) = await SeedReadyPairAsync(db);
        var id = await publication.QueuePairAsync(Source, package.Id, members, default);
        var job = await ClaimAsync(queue, ScheduledJobType.PublishProduct);
        var plan = Assert.IsType<PublicationDispatch>(await publication.PrepareAsync(id, job.Lease, Sid, default));
        Assert.True(plan.Simulation);
        Assert.Null(await publication.SimulateAsync(id, job.Lease, OtherSid, default));
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.SimulateAsync(id, job.Lease, Sid, default))?.State);
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.SimulateAsync(id, job.Lease, Sid, default))?.State);
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductIcEncDelivery WHERE status = 'Delivered' AND is_simulation = 1;"));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.IcEncInboundEmail;"));
        Assert.Empty(await db.Acknowledgements.GetPendingAsync(default));
    }

    /// <summary>Live bathymetric queueing is gated; simulation holds the candidate until an exact test decision arrives.</summary>
    [DpcSqlFact]
    public async Task BathymetricDeliveryWaitsForAnExactDecision() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var exports = db.CreateExternalExports();
        var publication = CreatePublication(db, queue, CatalogueProxy.Create(), SendToIcEncMode.Simulation);
        var id = Guid.NewGuid();
        var reserved = Assert.Single((await exports.StartAsync([(Bathymetric, 5, 1)], id, ProductSpecification.S102, ExportEngineKind.Hdf5, "producer", default))!);
        Assert.NotNull(await exports.CompleteAsync(Bathymetric, ProductSpecification.S102, id, 5, 1, true,
            reserved.Edition, "immutable exchange set"u8.ToArray(), null, "producer", default));
        Assert.Null(await publication.QueueExternalAsync(Bathymetric, id, SendToIcEncMode.Live, default));
        var jobId = Assert.IsType<Guid>(await publication.QueueExternalAsync(Bathymetric, id, SendToIcEncMode.Simulation, default));
        var job = await ClaimAsync(queue, ScheduledJobType.PublishProduct);
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.SimulateAsync(jobId, job.Lease, Sid, default))?.State);
        Assert.Null(await exports.StartAsync([(Bathymetric, 5, 1)], Guid.NewGuid(), ProductSpecification.S102, ExportEngineKind.Hdf5, "producer", default));
        Assert.False(await exports.AbandonAsync(Bathymetric, ProductSpecification.S102, id, "operator", default));
        var delivery = await db.QueryAsync<Guid>("SELECT delivery_id FROM dbo.ProductIcEncDelivery;");
        Assert.False(await exports.RecordSimulatedDecisionAsync(Bathymetric, ProductSpecification.S102, Guid.NewGuid(), delivery, true, "operator", default));
        Assert.True(await exports.RecordSimulatedDecisionAsync(Bathymetric, ProductSpecification.S102, id, delivery, true, "operator", default));
        Assert.False(await exports.RecordSimulatedDecisionAsync(Bathymetric, ProductSpecification.S102, id, delivery, false, "operator", default));
        Assert.Equal(5, await db.QueryAsync<int>("SELECT published_edition FROM dbo.ProductExportTrack;"));
        Assert.NotNull(await exports.StartAsync([(Bathymetric, 5, 1)], Guid.NewGuid(), ProductSpecification.S102, ExportEngineKind.Hdf5, "producer", default));
    }

    /// <summary>Rebuilding an acknowledged member reserves only its replacement and keeps the accepted sibling's original snapshot.</summary>
    [DpcSqlFact]
    public async Task MixedPairRebuildReservesOnlyTheFailedMember() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var catalogue = CatalogueProxy.Create();
        var publication = CreatePublication(db, queue, catalogue, SendToIcEncMode.Live);
        var (package, members) = await SeedReadyPairAsync(db);
        var sendId = await publication.QueuePairAsync(Source, package.Id, members, default, SendToIcEncMode.Live);
        var send = await ClaimAsync(queue, ScheduledJobType.PublishProduct);
        var dispatch = Assert.IsType<PublicationDispatch>(await publication.PrepareAsync(sendId, send.Lease, Sid, default));
        foreach (var transfer in dispatch.PairTransfers!) {
            Assert.NotNull(await publication.SubmitAsync(sendId, Sid, new(send.Lease, transfer.DeliveryId, true), default));
            var specification = Enum.Parse<ProductSpecification>(transfer.Specification);
            var outcome = specification == ProductSpecification.S101 ? IcEncDecision.Accepted : IcEncDecision.Rejected;
            Assert.NotNull(await db.Acknowledgements.RecordAsync(new(transfer.DatasetName, specification,
                transfer.Edition, transfer.Update, outcome, "fixture mail", IcEncAcknowledgementSource.Email,
                SourceEventId: Guid.NewGuid().ToString("D"), DeliveryId: transfer.DeliveryId), DateTime.UtcNow, default));
        }
        Assert.NotNull(await publication.FinishPairAsync(sendId, send.Lease, Sid, default));
        Assert.Equal(EncPackageFailureAcknowledgementStatus.Acknowledged,
            (await db.Packages.TryAcknowledgeFailureAsync(Source, package.Id, [dispatch.PairTransfers!.Single(t => t.Specification == "S57").DeliveryId], "test", DateTime.UtcNow)).Status);
        var workflow = new ScheduledEncWorkflow(queue, catalogue, Options.Create(new ScheduledJobOptions()),
            new ConfigurationBuilder().Build(), TimeProvider.System);
        var snapshotId = Assert.IsType<Guid>(await workflow.QueueManualAsync(Source, default));
        var job = await ClaimAsync(queue, ScheduledJobType.BuildEncSnapshot);
        Assert.Equal(snapshotId, job.JobId);
        Assert.NotNull(await workflow.ReadSnapshotAsync(snapshotId, job.Lease, Sid, default));
        Assert.Equal(ScheduledJobState.Succeeded, (await workflow.AcceptSnapshotAsync(snapshotId, Sid,
            new(job.Lease, "CellName: 101DK005ESBJG.000\n# rebuilt S-57", [], []), default))?.State);

        var s101 = (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!;
        var s57 = (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!;
        Assert.Equal(ProductState.AcceptedForDistribution, s101.State);
        Assert.Equal(ProductState.Exporting, s57.State);
        Assert.Equal(8, s57.CandidateEdition);
        Assert.Equal(3, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ScheduledJob WHERE package_id = @Id AND job_type = 2;", new { package.Id }));
        Assert.Equal("CellName: 101DK005ESBJG.000", await db.QueryAsync<string>(
            "SELECT dataset_yaml FROM dbo.ProductRevision WHERE product_revision_id = @Revision;",
            new { Revision = members.Single(m => m.Specification == ProductSpecification.S101).RevisionId }));
        Assert.Empty(await db.Acknowledgements.GetPendingAsync(default));
    }

    private static ScheduledPublication CreatePublication(DpcSqlDatabase db, ScheduledJobRepository queue, IS128Catalogue catalogue, SendToIcEncMode mode) =>
        new(queue, catalogue, db.Workflows, new FixedOptions<SendToIcEncOptions>(new() { Mode = mode }),
            new FixedOptions<BathymetricSurfaceDeliveryOptions>(new() { Mode = mode }),
            new BathymetricSurfaceService(catalogue, db.CreateExternalExports()), new IcEncResponseGenerator(),
            Options.Create(new ValidationEmailOptions { Mode = ValidationEmailMode.Simulation }), new EncCatalogueVersionFence(queue, catalogue), TimeProvider.System);

    private static async Task<(EncPackage Package, EncPackageSendMember[] Members)> SeedReadyPairAsync(DpcSqlDatabase db) {
        await db.Workflows.GetOrCreateTrackAsync(Source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 3, 5);
        await db.Workflows.GetOrCreateTrackAsync(Mapped, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 6, 2);
        var now = DateTime.UtcNow;
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = Source, S57DatasetName = Mapped,
            ScanFromUtc = now.AddMinutes(-2), DetectedAtUtc = now.AddMinutes(-1), DatasetYaml = "CellName: 101DK005ESBJG.000", SummaryYaml = "fixture" };
        Assert.True(await db.CreateEncPackageRepository().TryCreateScheduledAsync(package, new(new(3, 5, 4), new(6, 2, 7), 2), default));
        var members = new List<EncPackageSendMember>();
        foreach (var (name, specification, edition) in new[] { (Source, ProductSpecification.S101, 4), (Mapped, ProductSpecification.S57, 7) }) {
            var track = (await db.Workflows.GetTrackAsync(name, specification))!;
            var revision = (await db.Workflows.GetLatestRevisionIdAsync(track.Id, default))!.Value;
            await db.Workflows.AddArtifactAsync(new(track.Id, revision, ProductArtifactKind.ExchangeSet, name + ".zip",
                "application/zip", ExchangeSet(specification.ToString(), name), now));
            await db.Workflows.SetStateAsync(track.Id, ProductState.ReadyForDistribution, "fixture", now);
            members.Add(new(name, specification, edition, 0, revision));
        }
        return (package, members.ToArray());
    }

    private static byte[] ExchangeSet(string specification, string name) {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true)) {
            var root = specification == "S101" ? "S100_ROOT" : "ENC_ROOT";
            var entry = zip.CreateEntry($"{root}/{name}.000");
            entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var stream = entry.Open();
            stream.Write("exact test dataset"u8);
        }
        return buffer.ToArray();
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
            DatasetYaml = "CellName: 101DK005ESBJG.000", SummaryYaml = "fixture" };
        Assert.True(await db.CreateEncPackageRepository().TryCreateScheduledAsync(package,
            new(new(3, 5, 4), new(6, 2, 7), 2), default));
        await db.ExecuteAsync("UPDATE dbo.ProductExportTrack SET state = @Ready;", new { Ready = (int)ProductState.ReadyForDistribution });

        var disabled = db.CreateScheduledJobs();
        Assert.Null(await disabled.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.SchedulePublication), Sid, default));
        var tick = await ClaimAsync(queue, ScheduledJobType.SchedulePublication);
        Assert.Null(await publication.ScheduleSimulationAsync(tick.JobId, tick.Lease, OtherSid, default));
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.ScheduleSimulationAsync(tick.JobId, tick.Lease, Sid, default))?.State);
        Assert.Single(await queue.ListAsync(false, default), j => j.JobType == ScheduledJobType.PublishProduct);

        await db.ExecuteAsync("UPDATE dbo.ScheduledJob SET created_at_utc = DATEADD(second, -65, created_at_utc) WHERE job_id = @JobId;", tick);
        var next = await ClaimAsync(queue, ScheduledJobType.SchedulePublication);
        Assert.Equal(ScheduledJobState.Succeeded, (await publication.ScheduleSimulationAsync(next.JobId, next.Lease, Sid, default))?.State);
        Assert.Single(await queue.ListAsync(false, default), j => j.JobType == ScheduledJobType.PublishProduct);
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
