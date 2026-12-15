using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Dashboard;
using System.IO.Compression;
using System.Text.Json;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Verifies exact delivery and decision admission without contacting S-128 or the distributor.</summary>
public sealed class AcceptedDatasetSqlTests
{
    private const string Source = "101DK005ESBJG";
    private const string Mapped = "DK5ESBJG";
    private const string Sid = "S-1-5-21-1-2-3-1001";

    /// <summary>Acceptance queues one application only after every required member is accepted.</summary>
    [DpcSqlTheory]
    [InlineData(false, false, false, -1, false)]
    [InlineData(true, false, false, -1, false)]
    [InlineData(true, true, false, -1, false)]
    [InlineData(false, true, false, -1, false)]
    [InlineData(false, false, true, -1, false)]
    [InlineData(true, false, true, -1, false)]
    [InlineData(true, false, false, 0, true)]
    [InlineData(true, false, false, 1, true)]
    [InlineData(false, false, false, -1, true)]
    public async Task AcceptanceAndApplicationFollowExactDelivery(bool paired, bool rejectLast, bool simulation, int missing, bool recoverRegistration) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var catalogue = new Catalogue(paired);
        var fence = new EncCatalogueVersionFence(queue, catalogue);
        var mode = simulation ? SendToIcEncMode.Simulation : SendToIcEncMode.Live;
        var options = new DeliveryOptions(mode);
        var publication = new ScheduledPublication(queue, options, fence, TimeProvider.System, catalogue);
        var decisions = new EncPackageAcknowledgementRepository(db.ConnectionFactory, queue);
        var apply = new AcceptedEncPublicationWorkflow(queue, catalogue, TimeProvider.System);
        await db.Workflows.GetOrCreateTrackAsync(Source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 3, 0);
        if (paired)
            await db.Workflows.GetOrCreateTrackAsync(Mapped, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 6, 0);
        var at = DateTime.UtcNow;
        var package = new EncPackage {
            Id = Guid.NewGuid(), SourceDatasetName = Source, S57DatasetName = paired ? Mapped : null,
            ScanFromUtc = at.AddMinutes(-1), DetectedAtUtc = at, DatasetYaml = $"CellName: {Source}.000", SummaryYaml = ""
        };
        Assert.True(await db.Packages.TryCreateScheduledAsync(package, new(new(3, 0, 4), new(6, 0, 7), 3), default));
        var members = new List<EncPackageSendMember>();
        for (var index = 0; index < (paired ? 2 : 1); index++) {
            var export = await ClaimAsync(queue, ScheduledJobType.ExportDataset);
            var member = export.EncMember!;
            var s101 = member.Specification == "S101";
            var artifacts = s101 ? new[] { Part("ExchangeSet"), Part("CompilerIndex"), Part("CatalogueSignature") } : [Part("ExchangeSet")];
            Assert.Equal(ScheduledJobState.Succeeded,
                (await queue.SubmitEncAsync(export.JobId, export.Lease, Sid, true, null, artifacts, new byte[32], default))?.State);
            if (s101) {
                var validate = await ClaimAsync(queue, ScheduledJobType.ValidateDataset);
                Assert.Equal(member.RevisionId, validate.EncMember!.RevisionId);
                Assert.Equal(ScheduledJobState.Succeeded,
                    (await queue.SubmitEncAsync(validate.JobId, validate.Lease, Sid, true, true, [], new byte[32], default))?.State);
            } else {
                Assert.Equal(ProductState.ReadyForDistribution, (await db.Workflows.GetTrackAsync(member.DatasetName, ProductSpecification.S57))!.State);
            }
            members.Add(new(member.DatasetName, Enum.Parse<ProductSpecification>(member.Specification), member.Edition, member.Update, member.RevisionId));
        }
        var requests = await Task.WhenAll(publication.QueuePairAsync(Source, package.Id, members.ToArray(), default, mode),
            publication.QueuePairAsync(Source, package.Id, members.ToArray(), default, mode));
        var jobId = Assert.IsType<Guid>(Assert.Single(requests.Where(id => id.HasValue)));
        Assert.Null(await publication.QueuePairAsync(Source, package.Id, members.ToArray(), default, mode));
        Assert.Equal(Source, (await queue.GetAsync(jobId, default))!.PackageName);
        var delivery = await ClaimAsync(queue, ScheduledJobType.PublishDataset);
        Assert.Equal(jobId, delivery.JobId);
        if (simulation) {
            options.CurrentValue.Mode = SendToIcEncMode.Live;
            Assert.Null(await publication.PrepareAsync(jobId, delivery.Lease, Sid, default));
            Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery;"));
            options.CurrentValue.Mode = mode;
        }
        var transfers = await publication.PrepareAsync(jobId, delivery.Lease, Sid, default);
        Assert.NotNull(transfers);
        Assert.Equal(paired ? 2 : 1, transfers.Length);
        Assert.All(transfers, transfer => Assert.Equal(mode, transfer.Mode));
        Assert.Null(await publication.PrepareAsync(jobId, delivery.Lease, Sid, default));
        Assert.Equal(1, catalogue.FreshReads); // Preparation reads the pair once.
        Assert.True(await publication.IsTransferCurrentAsync(jobId, delivery.Lease, Sid, default, refreshCatalogue: true));
        Assert.Equal(2, catalogue.FreshReads); // One additional live observation for the entire pair.

        var outcomes = transfers.Select((input, index) => new PublicationOutcome(input.DeliveryId, index != missing)).ToArray();
        // An already executed handoff keeps its original mode even if the transport is disabled.
        options.CurrentValue.Mode = SendToIcEncMode.Disabled;
        var receipt = await publication.SubmitAsync(jobId, Sid, delivery.Lease, outcomes, default);
        options.CurrentValue.Mode = mode;
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await publication.SubmitAsync(jobId, Sid, delivery.Lease, outcomes, default));
        Assert.Null(await publication.SubmitAsync(jobId, Sid, delivery.Lease,
            outcomes.Select(outcome => outcome with { Delivered = !outcome.Delivered }).ToArray(), default));
        var expectedFreshReads = 2;
        if (missing >= 0) {
            var absent = transfers[missing];
            var peer = transfers[1 - missing];
            var outstanding = members.Single(m => m.RevisionId == absent.RevisionId);
            Assert.Null(await publication.QueuePairAsync(Source, package.Id, [outstanding], default, mode));
            if (missing == 0) {
                var accepted = new IcEncAcknowledgement(peer.DatasetName, Enum.Parse<ProductSpecification>(peer.Specification), peer.Edition,
                    peer.Update, IcEncDecision.Accepted, "peer-first", IcEncAcknowledgementSource.Manual, DeliveryId: peer.DeliveryId);
                Assert.Null((await decisions.RecordAsync(accepted, at, default))!.ApplicationJobId);
            }
            var reconciler = new IcEncDeliveryRepository(db.ConnectionFactory);
            var absentSpec = Enum.Parse<ProductSpecification>(absent.Specification);
            options.CurrentValue.Mode = SendToIcEncMode.Simulation;
            Assert.True(await reconciler.ReconcileOrphanedEncAsync(absent.DeliveryId, jobId, false, "confirmed absent", Sid, default, absent.DatasetName, absentSpec));
            Assert.True(await reconciler.ReconcileOrphanedEncAsync(absent.DeliveryId, jobId, false, "confirmed absent", Sid, default, absent.DatasetName, absentSpec));
            Assert.False(await reconciler.ReconcileOrphanedEncAsync(absent.DeliveryId, jobId, true, "conflict", Sid, default, absent.DatasetName, absentSpec));
            options.CurrentValue.Mode = mode;
            Assert.Null(await publication.QueuePairAsync(Source, package.Id, members.ToArray(), default, mode));
            var retryRequests = await Task.WhenAll(publication.QueuePairAsync(Source, package.Id, [outstanding], default, mode),
                publication.QueuePairAsync(Source, package.Id, [outstanding], default, mode));
            var retryId = Assert.IsType<Guid>(Assert.Single(retryRequests.Where(id => id.HasValue)));
            var retryDelivery = await ClaimAsync(queue, ScheduledJobType.PublishDataset);
            Assert.Equal(retryId, retryDelivery.JobId);
            var retryInput = Assert.Single((await publication.PrepareAsync(retryId, retryDelivery.Lease, Sid, default))!);
            Assert.Equal(absent.RevisionId, retryInput.RevisionId);
            Assert.NotEqual(absent.DeliveryId, retryInput.DeliveryId);
            Assert.Equal(ScheduledJobState.Succeeded, (await publication.SubmitAsync(retryId, Sid, retryDelivery.Lease,
                [new(retryInput.DeliveryId, true)], default))?.State);
            Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE product_revision_id = @RevisionId;", new { peer.RevisionId }));
            transfers[missing] = retryInput;
            expectedFreshReads++;
        }
        Assert.Equal(simulation ? transfers.Length : missing == 0 ? 1 : 0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status = 'Accepted';"));
        if (missing < 0)
            Assert.Equal(simulation ? ProductState.AcceptedForDistribution : ProductState.InTransit,
                (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);

        Guid? applicationId = null;
        if (simulation) {
            applicationId = await db.QueryAsync<Guid>("SELECT job_id FROM dbo.Job WHERE job_type = 6;");
            var history = await new ProductIcEncDeliveryHistoryRepository(db.ConnectionFactory).GetAsync(Source, "S101", default);
            var item = Assert.Single(history.Items);
            Assert.True(item.IsSimulation);
            Assert.Equal("Simulation", item.Decision?.Source);
            Assert.Equal("Accepted", item.Decision?.Outcome);
            var reporting = await new SqlDashboardReportingRepository(db.ConnectionFactory).LoadAsync(at.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1), null, default);
            Assert.Empty(reporting.Deliveries);
            var input = transfers[0];
            var manual = new IcEncAcknowledgement(input.DatasetName, Enum.Parse<ProductSpecification>(input.Specification), input.Edition,
                input.Update, IcEncDecision.Accepted, "not-a-real-notice", IcEncAcknowledgementSource.Manual, DeliveryId: input.DeliveryId);
            Assert.Null(await decisions.RecordAsync(manual, at, default));
        }
        else {
            for (var index = 0; index < transfers.Length; index++) {
                if (missing == 0 && index == 1) continue; // This peer was already accepted before the retry.
                var input = transfers[index];
                var decision = rejectLast && index == transfers.Length - 1 ? IcEncDecision.Rejected : IcEncDecision.Accepted;
                var notice = new IcEncAcknowledgement(input.DatasetName, Enum.Parse<ProductSpecification>(input.Specification),
                    input.Edition, input.Update, decision, $"notice-{index}", IcEncAcknowledgementSource.Manual, DeliveryId: input.DeliveryId);
                var result = await decisions.RecordAsync(notice, at, default);
                Assert.NotNull(result);
                applicationId = result.ApplicationJobId;
                if (index < transfers.Length - 1 && missing != 0 || decision == IcEncDecision.Rejected)
                    Assert.Null(applicationId);
                else
                    Assert.Equal(applicationId, (await decisions.RecordAsync(notice, at, default))?.ApplicationJobId);
            }
        }

        Assert.Equal(rejectLast ? 0 : 1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type = 6;"));
        if (rejectLast) {
            Assert.Null(applicationId);
            var rejected = transfers[^1];
            var snapshotUtc = DateTime.SpecifyKind(await db.QueryAsync<DateTime>("SELECT CONVERT(datetime2(7), scan_through_utc) FROM dbo.Job WHERE job_type = 2 AND revision_id = @RevisionId;", new { rejected.RevisionId }), DateTimeKind.Utc);
            var newerEdit = snapshotUtc.AddMinutes(2);
            var acknowledgedAt = snapshotUtc.AddMinutes(3);
            await db.ExecuteAsync("UPDATE dbo.JobRunState SET observed_through_utc = CONVERT(datetime2(7), @Observed, 127) WHERE source_dataset_name = @Source;",
                new { Source, Observed = newerEdit.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture) });
            var before = (await db.Packages.GetReplayBoundsAsync())[Source];
            Assert.Equal(EncPackageFailureAcknowledgementStatus.Conflict,
                (await db.Packages.TryAcknowledgeFailureAsync(Source + "X", [rejected.DeliveryId], Sid, acknowledgedAt)).Status);
            Assert.Equal(EncPackageFailureAcknowledgementStatus.Conflict,
                (await db.Packages.TryAcknowledgeFailureAsync(Source, [Guid.NewGuid()], Sid, acknowledgedAt)).Status);
            var acknowledged = await db.Packages.TryAcknowledgeFailureAsync(Source, [rejected.DeliveryId], Sid, acknowledgedAt);
            Assert.Equal(EncPackageFailureAcknowledgementStatus.Acknowledged, acknowledged.Status);
            Assert.Equal(paired ? before : snapshotUtc, (await db.Packages.GetReplayBoundsAsync())[Source]);
            Assert.Equal(newerEdit, await db.QueryAsync<DateTime>("SELECT observed_through_utc FROM dbo.JobRunState WHERE source_dataset_name = @Source;", new { Source }));
            Assert.Equal(EncPackageFailureAcknowledgementStatus.AlreadyAcknowledged,
                (await db.Packages.TryAcknowledgeFailureAsync(Source, [rejected.DeliveryId], Sid, acknowledgedAt.AddMinutes(1))).Status);
            Assert.Equal(paired ? ProductState.ChangesDetected : ProductState.Idle,
                (await db.Workflows.GetTrackAsync(rejected.DatasetName, Enum.Parse<ProductSpecification>(rejected.Specification)))!.State);
            if (paired) {
                var retained = transfers[0];
                Assert.Equal(ProductState.AcceptedForDistribution,
                    (await db.Workflows.GetTrackAsync(retained.DatasetName, Enum.Parse<ProductSpecification>(retained.Specification)))!.State);
                Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.EncPackage WHERE package_id = @Id;", new { package.Id }));
            }
            return;
        }

        if (simulation && !paired) {
            // Model a previously accepted revision with no catalogue job in the test database.
            await db.ExecuteAsync("DELETE FROM dbo.Job WHERE job_id = @Id AND job_type = 6 AND state = 0;", new { Id = applicationId });
            Assert.True(await apply.CanCatalogueAsync(Source, package.Id, default));
            var replacement = await apply.CatalogueAsync(Source, package.Id, default);
            Assert.NotNull(replacement);
            Assert.NotEqual(applicationId, replacement);
            applicationId = replacement;
        }
        var application = await ClaimAsync(queue, ScheduledJobType.CatalogueDataset);
        Assert.Equal(applicationId, application.JobId);
        Assert.Equal(Source, (await queue.GetAsync(application.JobId, default))!.PackageName);
        Assert.False(await queue.IsCataloguedAsync(Source, ProductSpecification.S101, package.Id, default));
        Assert.False(await queue.IsCataloguedAsync(Source, ProductSpecification.S101, Guid.NewGuid(), default));
        options.CurrentValue.Mode = SendToIcEncMode.Disabled;
        Assert.True(await apply.IsCurrentAsync(application.JobId, application.Lease, Sid, default));
        if (!simulation) {
            Assert.Null(await apply.CompleteAsync(application.JobId, application.Lease, Sid, default));
            Assert.Equal(expectedFreshReads + 1, catalogue.FreshReads);
        }
        await using var bytes = await apply.PrepareAsync(application.JobId, application.Lease, Sid, default);
        Assert.NotNull(bytes);
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true)) {
            await using var metadata = archive.GetEntry("plan.json")!.Open();
            Assert.Equal(mode, (await JsonSerializer.DeserializeAsync<AcceptedEncPublication>(metadata))!.Mode);
        }
        catalogue.Written = !simulation;
        Assert.Equal(3, (await catalogue.ReadMappedEncVersionsAsync(Source, default)).S101!.Edition);
        if (recoverRegistration)
            await db.ExecuteAsync("UPDATE dbo.Job SET max_attempts = attempt WHERE job_id = @JobId;", application);
        await db.ExecuteAsync("""
            UPDATE dbo.Job SET lease_expires_at_utc = DATEADD(second, -1, SYSUTCDATETIME()) WHERE job_id = @JobId;
            """, application);
        Assert.Null(await apply.CompleteAsync(application.JobId, application.Lease, Sid, default));
        Assert.Null(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.CatalogueDataset), Sid, default));
        Guid expectedRetryId = application.JobId;
        if (recoverRegistration) {
            Assert.False(await apply.CanCatalogueAsync(Source, package.Id, default));
            await db.ExecuteAsync("UPDATE dbo.Job SET finished_at_utc = DATEADD(second, -31, SYSUTCDATETIME()) WHERE job_id = @JobId;", application);
            Assert.True(await apply.CanCatalogueAsync(Source, package.Id, default));
            var recoveryRequests = await Task.WhenAll(apply.CatalogueAsync(Source, package.Id, default), apply.CatalogueAsync(Source, package.Id, default));
            expectedRetryId = Assert.IsType<Guid>(Assert.Single(recoveryRequests.Distinct()));
            Assert.NotEqual(application.JobId, expectedRetryId);
            Assert.False(await apply.CanCatalogueAsync(Source, package.Id, default));
            Assert.Equal(expectedRetryId, await apply.CatalogueAsync(Source, package.Id, default));
        } else {
            await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc = SYSUTCDATETIME() WHERE job_id = @JobId;", application);
        }
        var retry = await ClaimAsync(queue, ScheduledJobType.CatalogueDataset);
        Assert.Equal(expectedRetryId, retry.JobId);
        Assert.NotEqual(application.Lease, retry.Lease);
        await using var retryBytes = await apply.PrepareAsync(retry.JobId, retry.Lease, Sid, default);
        Assert.NotNull(retryBytes);
        var applicationReceipt = await apply.CompleteAsync(retry.JobId, retry.Lease, Sid, default);
        Assert.Equal(ScheduledJobState.Succeeded, applicationReceipt?.State);
        Assert.Equal(applicationReceipt, await apply.CompleteAsync(retry.JobId, retry.Lease, Sid, default));
        Assert.Equal(expectedFreshReads + (simulation ? 0 : 2), catalogue.FreshReads); // Replay does not scan again.
        // Both package-level jobs keep their source identity even after the live package is retired.
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.EncPackage WHERE package_id = @Id;", new { package.Id }));
        Assert.Equal(Source, (await queue.GetAsync(jobId, default))!.PackageName);
        Assert.Equal(Source, (await queue.GetAsync(application.JobId, default))!.PackageName);
        Assert.True(await queue.IsCataloguedAsync(Source, ProductSpecification.S101, package.Id, default));
        Assert.False(await queue.IsCataloguedAsync(Source, ProductSpecification.S101, Guid.NewGuid(), default));
        Assert.Equal(simulation ? 3 : 4, (await catalogue.ReadMappedEncVersionsAsync(Source, default)).S101!.Edition);
        Assert.Equal(simulation ? 3 : 4, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.PublishedEdition);
        if (simulation)
            Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE owner = 'IC-ENC acceptance' AND state = @State;", new { State = ProductState.Published }));
        Assert.Equal(ProductState.Idle, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        if (paired)
            Assert.Equal(ProductState.Idle, (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!.State);
    }

    private static async Task<ClaimedJob> ClaimAsync(ScheduledJobRepository queue, ScheduledJobType type) =>
        Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), type), Sid, default));

    private static ScheduledJobRepository.EncOutput Part(string kind) =>
        new(kind, $"{kind}.bin", new FormFile(new MemoryStream([1]), 0, 1, kind, $"{kind}.bin"), new byte[32]);

    private sealed class Catalogue(bool paired) : IS128Catalogue
    {
        internal bool Written { get; set; }
        internal int FreshReads { get; private set; }
        private bool _observedWrite;
        public bool IsAvailable => true;
        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token) =>
            Task.FromResult<(ElectronicProductVersion?, ElectronicProductVersion?)>((new(Source, _observedWrite ? 4 : 3, 0),
                paired ? new(Mapped, _observedWrite ? 7 : 6, 0) : null));

        public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadFreshMappedEncVersionsAsync(string source, CancellationToken token) {
            FreshReads++;
            _observedWrite = Written;
            return ReadMappedEncVersionsAsync(source, token);
        }

        public ElectronicProduct? ElectronicProduct(string name, string? specification = null) => throw new NotSupportedException();
        public ElectronicProduct? ResolveExportProduct(string name) => throw new NotSupportedException();
        public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification) => throw new NotSupportedException();
        public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) => throw new NotSupportedException();
        public Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token) => throw new NotSupportedException();
        public Task<string?> GetDatasetBoundary(string datasetName, string specification, CancellationToken token) => throw new NotSupportedException();
        public IEnumerator<string> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class DeliveryOptions(SendToIcEncMode mode) : IOptionsMonitor<SendToIcEncOptions>
    {
        public SendToIcEncOptions CurrentValue { get; } = new() { Mode = mode };
        public SendToIcEncOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<SendToIcEncOptions, string?> listener) => null;
    }
}
