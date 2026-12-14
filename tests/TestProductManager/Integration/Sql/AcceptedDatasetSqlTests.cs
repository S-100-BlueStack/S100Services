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
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task AcceptanceAndApplicationFollowExactDelivery(bool paired, bool rejectLast, bool simulation) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var catalogue = new Catalogue(paired);
        var fence = new EncCatalogueVersionFence(queue, catalogue);
        var mode = simulation ? SendToIcEncMode.Simulation : SendToIcEncMode.Live;
        var options = new DeliveryOptions(mode);
        var publication = new ScheduledPublication(queue, options, fence, TimeProvider.System, catalogue);
        var decisions = new EncPackageAcknowledgementRepository(db.ConnectionFactory, queue);
        var apply = new AcceptedEncPublicationWorkflow(queue, catalogue, TimeProvider.System, options);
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
            var validate = await ClaimAsync(queue, ScheduledJobType.ValidateDataset);
            Assert.Equal(member.RevisionId, validate.EncMember!.RevisionId);
            Assert.Equal(ScheduledJobState.Succeeded,
                (await queue.SubmitEncAsync(validate.JobId, validate.Lease, Sid, true, true, [], new byte[32], default))?.State);
            members.Add(new(member.DatasetName, Enum.Parse<ProductSpecification>(member.Specification), member.Edition, member.Update, member.RevisionId));
        }
        var requests = await Task.WhenAll(publication.QueuePairAsync(Source, package.Id, members.ToArray(), default, mode),
            publication.QueuePairAsync(Source, package.Id, members.ToArray(), default, mode));
        var jobId = Assert.IsType<Guid>(Assert.Single(requests.Where(id => id.HasValue)));
        Assert.Null(await publication.QueuePairAsync(Source, package.Id, members.ToArray(), default, mode));
        Assert.Equal(Source, (await queue.GetAsync(jobId, default))!.DatasetName);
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

        var outcomes = transfers.Select(input => new PublicationOutcome(input.DeliveryId, true)).ToArray();
        if (simulation) {
            options.CurrentValue.Mode = SendToIcEncMode.Live;
            Assert.Null(await publication.SubmitAsync(jobId, Sid, delivery.Lease, outcomes, default));
            options.CurrentValue.Mode = mode;
        }
        var receipt = await publication.SubmitAsync(jobId, Sid, delivery.Lease, outcomes, default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await publication.SubmitAsync(jobId, Sid, delivery.Lease, outcomes, default));
        Assert.Null(await publication.SubmitAsync(jobId, Sid, delivery.Lease,
            outcomes.Select(outcome => outcome with { Delivered = false }).ToArray(), default));
        Assert.Equal(simulation ? transfers.Length : 0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status = 'Accepted';"));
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
                var input = transfers[index];
                var decision = rejectLast && index == transfers.Length - 1 ? IcEncDecision.Rejected : IcEncDecision.Accepted;
                var notice = new IcEncAcknowledgement(input.DatasetName, Enum.Parse<ProductSpecification>(input.Specification),
                    input.Edition, input.Update, decision, $"notice-{index}", IcEncAcknowledgementSource.Manual, DeliveryId: input.DeliveryId);
                var result = await decisions.RecordAsync(notice, at, default);
                Assert.NotNull(result);
                applicationId = result.ApplicationJobId;
                if (index < transfers.Length - 1 || decision == IcEncDecision.Rejected)
                    Assert.Null(applicationId);
                else
                    Assert.Equal(applicationId, (await decisions.RecordAsync(notice, at, default))?.ApplicationJobId);
            }
        }

        Assert.Equal(rejectLast ? 0 : 1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type = 6;"));
        if (rejectLast) {
            Assert.Null(applicationId);
            return;
        }

        var application = await ClaimAsync(queue, ScheduledJobType.ApplyAcceptedDataset);
        Assert.Equal(applicationId, application.JobId);
        Assert.Equal(Source, (await queue.GetAsync(application.JobId, default))!.DatasetName);
        if (simulation) {
            options.CurrentValue.Mode = SendToIcEncMode.Live;
            Assert.False(await apply.IsModeCurrentAsync(application.JobId, application.Lease, Sid, default));
            Assert.Null(await apply.PrepareAsync(application.JobId, application.Lease, Sid, default));
            options.CurrentValue.Mode = mode;
        }
        Assert.True(await apply.IsModeCurrentAsync(application.JobId, application.Lease, Sid, default));
        Assert.Null(await apply.CompleteAsync(application.JobId, application.Lease, Sid, default));
        Assert.Equal(3, catalogue.FreshReads);
        await using var bytes = await apply.PrepareAsync(application.JobId, application.Lease, Sid, default);
        Assert.NotNull(bytes);
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true)) {
            await using var metadata = archive.GetEntry("plan.json")!.Open();
            Assert.Equal(mode, (await JsonSerializer.DeserializeAsync<AcceptedEncPublication>(metadata))!.Mode);
        }
        catalogue.Written = true;
        Assert.Equal(3, (await catalogue.ReadMappedEncVersionsAsync(Source, default)).S101!.Edition);
        await db.ExecuteAsync("""
            UPDATE dbo.Job SET lease_expires_at_utc = DATEADD(second, -1, SYSUTCDATETIME()) WHERE job_id = @JobId;
            """, application);
        Assert.Null(await apply.CompleteAsync(application.JobId, application.Lease, Sid, default));
        Assert.Null(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ApplyAcceptedDataset), Sid, default));
        await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc = SYSUTCDATETIME() WHERE job_id = @JobId;", application);
        var retry = await ClaimAsync(queue, ScheduledJobType.ApplyAcceptedDataset);
        Assert.Equal(application.JobId, retry.JobId);
        Assert.NotEqual(application.Lease, retry.Lease);
        await using var retryBytes = await apply.PrepareAsync(retry.JobId, retry.Lease, Sid, default);
        Assert.NotNull(retryBytes);
        var applicationReceipt = await apply.CompleteAsync(retry.JobId, retry.Lease, Sid, default);
        Assert.Equal(ScheduledJobState.Succeeded, applicationReceipt?.State);
        Assert.Equal(applicationReceipt, await apply.CompleteAsync(retry.JobId, retry.Lease, Sid, default));
        Assert.Equal(4, catalogue.FreshReads); // Replay does not scan again.
        // Both package-level jobs keep their source identity even after the live package is retired.
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.EncPackage WHERE package_id = @Id;", new { package.Id }));
        Assert.Equal(Source, (await queue.GetAsync(jobId, default))!.DatasetName);
        Assert.Equal(Source, (await queue.GetAsync(application.JobId, default))!.DatasetName);
        Assert.Equal(4, (await catalogue.ReadMappedEncVersionsAsync(Source, default)).S101!.Edition);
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
