using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI;
using ProductCatalogueAPI.Controllers;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Artifacts;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Locking;
using ProductCatalogueAPI.Services.Operations;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises the real ENC routes and queue against a unique disposable SQL database.</summary>
public sealed class ManualEncExportHttpTests
{
    private const string Source = "101DK005ESBJG";
    private const string Mapped = "DK5ESBJG";
    private const string Bathymetric = "102DK00TEST";
    private const string Snapshot = "CellName: 101DK005ESBJG.000\nEdition: 4\n";
    private const string Export = "export/" + Source;
    private const string DryRun = Export + "/dry-run";
    private readonly Guid _instance = Guid.NewGuid();

    /// <summary>Verifies exact compiler reservations, automatic SevenCs work, stale lease rejection, and downloadable output.</summary>
    [DpcSqlTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ManualExportStoresResultsAndValidationOnTheReservedRevision(bool passed, bool simulatePublication) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db, simulatePublication: simulatePublication);
        using var http = OpenClient(api);

        using var idle = await http.PostAsync(Export, null);
        Assert.Equal(HttpStatusCode.Conflict, idle.StatusCode);
        using var wrongSpecification = await http.PostAsync(DryRun + "?productSpecification=S102", null);
        Assert.Equal(HttpStatusCode.NotFound, wrongSpecification.StatusCode);
        using var accepted = await http.PostAsync(DryRun, null);
        var snapshotId = await ReadAcceptedJobAsync(accepted);
        Assert.Equal("/pc/jobs/" + snapshotId, accepted.Headers.Location?.AbsolutePath);
        var queued = await http.GetFromJsonAsync<ScheduledJobStatus>(accepted.Headers.Location);
        Assert.Equal((ScheduledJobType.ExportDataset, ScheduledJobState.Pending), (queued!.JobType, queued.State));
        Assert.Equal(Source, queued.DatasetName);

        var snapshot = await ClaimAsync(http, ScheduledJobType.ExportDataset);
        Assert.Equal(snapshotId, snapshot.JobId);
        using var plan = await http.PutAsJsonAsync($"jobs/{snapshotId}/verify", new VerifyJobRequest(snapshot.Lease, Prepare: true));
        var snapshotPlan = (await ReadAsync<JobLeaseStatus>(plan)).Snapshot!;
        Assert.Equal(4, snapshotPlan.Edition);
        Assert.Null(snapshotPlan.ManualWindow);
        Assert.Empty(snapshotPlan.RequiredFeatures);
        // Exports are not authorized to report archive observations; DPC owns those receipts.
        var fabricatedChange = new EncFeatureChange(Guid.NewGuid().ToString("B"), "DepthArea", snapshotPlan.ThroughUtc, false, true, ["depthRangeMinimumValue"]);
        using var rejectedArchiveReceipt = await http.PutAsJsonAsync($"jobs/{snapshotId}/receipt",
            new CompleteJobRequest(snapshot.Lease, Snapshot: new(snapshot.Lease, Snapshot, [], [fabricatedChange])));
        Assert.Equal(HttpStatusCode.Conflict, rejectedArchiveReceipt.StatusCode);
        Assert.Equal(ScheduledJobState.Succeeded, await CompleteSnapshotAsync(http, snapshot));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.JobRunState WHERE job_name = 'DetectENCChanges';"));

        var claims = new[] { await ClaimAsync(http, ScheduledJobType.ExportDataset), await ClaimAsync(http, ScheduledJobType.ExportDataset) };
        var s101 = Assert.Single(claims, c => c.EncMember!.Specification == "S101");
        var s57 = Assert.Single(claims, c => c.EncMember!.Specification == "S57");
        Assert.Equal((3, 5, 4, 0), Version(s101));
        Assert.Equal((6, 2, 7, 0), Version(s57));
        Assert.NotEqual(s101.EncMember!.RevisionId, s57.EncMember!.RevisionId);
        Assert.Equal(Source, (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{s101.JobId}"))!.DatasetName);
        Assert.Equal(Mapped, (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{s57.JobId}"))!.DatasetName);
        var listed = (await http.GetFromJsonAsync<ScheduledJobStatus[]>("jobs"))!;
        Assert.Equal(Source, Assert.Single(listed, job => job.JobId == snapshotId).DatasetName);
        Assert.Equal(Source, Assert.Single(listed, job => job.JobId == s101.JobId).DatasetName);
        Assert.Equal(Mapped, Assert.Single(listed, job => job.JobId == s57.JobId).DatasetName);
        Assert.Equal(Encoding.Unicode.GetBytes(Snapshot), await ReadInputAsync(http, s101));
        Assert.Equal(Encoding.Unicode.GetBytes(Snapshot), await ReadInputAsync(http, s57));

        var s57ExchangeSet = ExchangeSet(s57);
        Assert.Equal(ScheduledJobState.Succeeded, await SubmitAsync(http, s57, null, ("ExchangeSet", Mapped + ".zip", s57ExchangeSet)));
        using var noValidation = await http.PutAsJsonAsync("jobs/claim", new ClaimJobRequest(_instance, Guid.NewGuid(), ScheduledJobType.ValidateDataset));
        Assert.Equal(HttpStatusCode.NoContent, noValidation.StatusCode);

        var exchangeSet = ExchangeSet(s101);
        using (var wrongSignature = await SubmitResultAsync(http, s101, null, ("ExchangeSet", Source + ".zip", exchangeSet),
            ("CatalogueSignature", "CATALOG.SIGN", [9]), ("CompilerIndex", "cell.idx", [2]))) {
            Assert.Equal(HttpStatusCode.BadRequest, wrongSignature.StatusCode);
            Assert.Equal(EncReceiptRejection.CatalogueSignatureMismatch, wrongSignature.Headers.GetValues(EncReceiptRejection.HeaderName).Single());
        }
        using (var missingIndex = await SubmitResultAsync(http, s101, null, ("ExchangeSet", Source + ".zip", exchangeSet),
            ("CatalogueSignature", "CATALOG.SIGN", [1]))) {
            Assert.Equal(HttpStatusCode.Conflict, missingIndex.StatusCode);
        }
        Assert.Empty(await ArtifactsAsync(http, s101));
        Assert.Equal(ScheduledJobState.Succeeded, await SubmitAsync(http, s101, null, ("ExchangeSet", Source + ".zip", exchangeSet),
            ("CatalogueSignature", "CATALOG.SIGN", [1]), ("CompilerIndex", "cell.idx", [2])));
        Assert.Equal(ProductState.Validating, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);

        using var alreadyValidating = await http.PutAsync($"validation/{Mapped}", null);
        Assert.Equal(HttpStatusCode.Conflict, alreadyValidating.StatusCode);
        var validation = await ClaimAsync(http, ScheduledJobType.ValidateDataset);
        Assert.Equal(Source, (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{validation.JobId}"))!.DatasetName);
        Assert.Equal(1, validation.Attempt);
        Assert.Equal(s101.EncMember.RevisionId, validation.EncMember!.RevisionId);
        Assert.Equal(exchangeSet, await ReadInputAsync(http, validation));
        Assert.Equal(3, (await ArtifactsAsync(http, s101)).Length);
        Assert.Equal(ProductState.Validating, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        if (simulatePublication) {
            using var blocked = await http.PutAsync($"publication/{Mapped}", null);
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        }

        var diagnostic = Encoding.UTF8.GetBytes(passed ? "Validation finished." : "One critical finding.");
        Assert.Equal(ScheduledJobState.Succeeded, await SubmitAsync(http, validation, passed, ("ValidationDiagnostic", "cell.vld", diagnostic)));
        Assert.Equal(passed ? ProductState.ReadyForDistribution : ProductState.Error,
            (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        Assert.Equal(ProductState.ReadyForDistribution, (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!.State);
        using var alreadyValidated = await http.PutAsync($"validation/{Mapped}", null);
        Assert.Equal(HttpStatusCode.Conflict, alreadyValidated.StatusCode);

        var files = await ArtifactsAsync(http, s101);
        Assert.Equal(4, files.Length);
        Assert.All(files, f => Assert.Equal(s101.EncMember.RevisionId, f.RevisionId));
        var storedExchangeSet = Assert.Single(files, f => f.Kind == "ExchangeSet");
        Assert.Equal(validation.EncMember.ExchangeSetId, storedExchangeSet.ArtifactId);
        Assert.Equal(exchangeSet, await http.GetByteArrayAsync($"artifact/{storedExchangeSet.ArtifactId}/download"));
        var storedDiagnostic = Assert.Single(files, f => f.Kind == "ValidationDiagnostic");
        Assert.Equal(diagnostic, await http.GetByteArrayAsync($"artifact/{storedDiagnostic.ArtifactId}/download"));

        if (simulatePublication) {
            var sourceTrack = (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!;
            await db.Workflows.SetStateAsync(sourceTrack.Id, ProductState.InTransit, "test", DateTime.UtcNow);
            using var mixed = await http.PutAsync($"publication/{Mapped}", null);
            Assert.Equal(HttpStatusCode.Conflict, mixed.StatusCode);
            await db.Workflows.SetStateAsync(sourceTrack.Id, ProductState.ReadyForDistribution, "test", DateTime.UtcNow);
            using var publish = await http.PutAsync($"publication/{Mapped}", null);
            var publishId = await ReadAcceptedJobAsync(publish);
            var publication = await ClaimAsync(http, ScheduledJobType.PublishDataset);
            Assert.Equal(publishId, publication.JobId);
            using var prepared = await http.PutAsJsonAsync($"jobs/{publishId}/verify", new VerifyJobRequest(publication.Lease, Prepare: true));
            var transfers = (await ReadAsync<JobLeaseStatus>(prepared)).Publication!;
            Assert.Equal(2, transfers.Length);
            Assert.All(transfers, transfer => Assert.Equal(SendToIcEncMode.Simulation, transfer.Mode));
            foreach (var transfer in transfers) {
                using var input = await http.PostAsJsonAsync($"jobs/{publishId}/input", new JobInputRequest(publication.Lease, transfer.DeliveryId));
                Assert.Equal(HttpStatusCode.OK, input.StatusCode);
                Assert.Equal(transfer.Specification == "S101" ? exchangeSet : s57ExchangeSet, await input.Content.ReadAsByteArrayAsync());
            }
            var outcome = new CompleteJobRequest(publication.Lease, Transfers: transfers.Select(t => new PublicationOutcome(t.DeliveryId, true)).ToArray());
            using var receipt = await http.PutAsJsonAsync($"jobs/{publishId}/receipt", outcome);
            Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(receipt)).State);
            Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status = 'Accepted';"));
            var application = await ClaimAsync(http, ScheduledJobType.ApplyAcceptedDataset);
            using var bytes = await http.PostAsJsonAsync($"jobs/{application.JobId}/input", new JobInputRequest(application.Lease));
            Assert.Equal(HttpStatusCode.OK, bytes.StatusCode);
            using var archive = new ZipArchive(new MemoryStream(await bytes.Content.ReadAsByteArrayAsync()));
            using var metadata = archive.GetEntry("plan.json")!.Open();
            Assert.Equal(SendToIcEncMode.Simulation, (await System.Text.Json.JsonSerializer.DeserializeAsync<AcceptedEncPublication>(metadata))!.Mode);
        }
    }

    /// <summary>Claims only inspect readiness and SQL; verification uses cached versions and rejects stale reservations.</summary>
    [DpcSqlFact]
    public async Task MemberClaimDoesNotReadCatalogueAndVerificationRejectsChangedVersion() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var catalogue = DispatchProxy.Create<IS128Catalogue, Catalogue>();
        var observed = (Catalogue)catalogue;
        await using var api = await StartApiAsync(db, catalogue);
        using var http = OpenClient(api);
        using var accepted = await http.PostAsync(DryRun, null);
        await ReadAcceptedJobAsync(accepted);
        var snapshot = await ClaimAsync(http, ScheduledJobType.ExportDataset);
        Assert.Equal(ScheduledJobState.Succeeded, await CompleteSnapshotAsync(http, snapshot));

        var before = observed.VersionReads;
        observed.Available = false;
        using var unavailableClaim = await http.PutAsJsonAsync("jobs/claim", new ClaimJobRequest(_instance, Guid.NewGuid(), ScheduledJobType.ExportDataset));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableClaim.StatusCode);
        Assert.Equal(before, observed.VersionReads);
        observed.Available = true;
        var member = await ClaimAsync(http, ScheduledJobType.ExportDataset);
        Assert.NotNull(member.EncMember);
        Assert.Equal(1, member.Attempt);
        Assert.Equal(before, observed.VersionReads);

        using var verified = await http.PutAsJsonAsync($"jobs/{member.JobId}/verify", new VerifyJobRequest(member.Lease, Prepare: true));
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        Assert.Equal(before + 1, observed.VersionReads);
        using var renewal = await http.PutAsJsonAsync($"jobs/{member.JobId}/verify", new VerifyJobRequest(member.Lease, Renew: true));
        Assert.Equal(HttpStatusCode.OK, renewal.StatusCode);
        Assert.Equal(before + 1, observed.VersionReads);

        observed.Available = false;
        using var unavailableVerify = await http.PutAsJsonAsync($"jobs/{member.JobId}/verify", new VerifyJobRequest(member.Lease, Prepare: true));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableVerify.StatusCode);
        Assert.Equal(ScheduledJobState.Running, (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{member.JobId}"))!.State);
        observed.Available = true;
        observed.SourceEdition = 4;
        using var stale = await http.PutAsJsonAsync($"jobs/{member.JobId}/verify", new VerifyJobRequest(member.Lease, Prepare: true));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(before + 2, observed.VersionReads);
        Assert.Equal(0, observed.FreshReads);
        Assert.Equal(ScheduledJobState.Superseded, (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{member.JobId}"))!.State);
    }

    /// <summary>A mapped export cannot silently reserve a different member if the catalogue refreshes during admission.</summary>
    [DpcSqlFact]
    public async Task ChangedMappingDoesNotAdmitDifferentS57Dataset() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var catalogue = DispatchProxy.Create<IS128Catalogue, Catalogue>();
        ((Catalogue)catalogue).MappedName = "DKOTHER";
        await using var api = await StartApiAsync(db, catalogue);
        using var http = OpenClient(api);
        using var response = await http.PostAsync($"export/{Mapped}/dry-run", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job;"));
    }

    /// <summary>Coalesces active requests, but starts a fresh job after a terminal export failure.</summary>
    [DpcSqlFact]
    public async Task FailedExportIsNotRetriedAndNewRequestGetsNewJob() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db);
        using var http = OpenClient(api);
        using var initial = await http.PostAsync(DryRun, null);
        var snapshotId = await ReadAcceptedJobAsync(initial);
        using var duplicate = await http.PostAsync($"export/{Mapped}/dry-run", null);
        Assert.Equal(snapshotId, await ReadAcceptedJobAsync(duplicate));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE work_key = @Source AND job_type = 2 AND revision_id IS NULL;", new { Source }));
        var snapshot = await ClaimAsync(http, ScheduledJobType.ExportDataset);
        Assert.Equal(snapshotId, snapshot.JobId);
        using var failed = await http.PutAsJsonAsync($"jobs/{snapshotId}/fail", new FailJobRequest(snapshot.Lease, JobFailureCode.ExecutionFailed));
        Assert.Equal(ScheduledJobState.Failed, (await ReadAsync<JobReceipt>(failed)).State);
        using var noRetry = await http.PutAsJsonAsync("jobs/claim", new ClaimJobRequest(_instance, Guid.NewGuid(), ScheduledJobType.ExportDataset));
        Assert.Equal(HttpStatusCode.NoContent, noRetry.StatusCode);
        using var next = await http.PostAsync(DryRun, null);
        var nextId = await ReadAcceptedJobAsync(next);
        Assert.NotEqual(snapshotId, nextId);
        var fresh = await ClaimAsync(http, ScheduledJobType.ExportDataset);
        Assert.Equal(nextId, fresh.JobId);
        Assert.Equal(1, fresh.Attempt);
        Assert.Equal(ScheduledJobState.Succeeded, await CompleteSnapshotAsync(http, fresh));
        var claims = new[] { await ClaimAsync(http, ScheduledJobType.ExportDataset), await ClaimAsync(http, ScheduledJobType.ExportDataset) };
        foreach (var claim in claims) {
            using var failure = await http.PutAsJsonAsync($"jobs/{claim.JobId}/fail", new FailJobRequest(claim.Lease, JobFailureCode.ExecutionFailed));
            Assert.Equal(ScheduledJobState.Failed, (await ReadAsync<JobReceipt>(failure)).State);
        }
        using var noCompilerRetry = await http.PutAsJsonAsync("jobs/claim", new ClaimJobRequest(_instance, Guid.NewGuid(), ScheduledJobType.ExportDataset));
        Assert.Equal(HttpStatusCode.NoContent, noCompilerRetry.StatusCode);
        using var afterCompilerFailure = await http.PostAsync(DryRun, null);
        Assert.NotEqual(nextId, await ReadAcceptedJobAsync(afterCompilerFailure));
    }

    /// <summary>Production rejects the test override and leaves the queue empty.</summary>
    [DpcSqlFact]
    public async Task ProductionCannotQueueADryRun() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db, environment: "Production");
        using var http = OpenClient(api);
        using var response = await http.PostAsync(DryRun, null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job;"));
    }

    /// <summary>Marks both ENC tracks through the product endpoint and queues one export through the leased receipt.</summary>
    [DpcSqlFact]
    public async Task EncDetectionMarksBothMembersExactlyOnce() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db);
        using var http = OpenClient(api);
        using var enqueue = await http.PostAsJsonAsync("jobs", new EnqueueRecurringJob(Guid.NewGuid(), ScheduledJobType.DetectENCChanges));
        var jobId = await ReadAcceptedJobAsync(enqueue);
        var scan = await ClaimAsync(http, ScheduledJobType.DetectENCChanges);
        Assert.Equal(jobId, scan.JobId);
        using var verify = await http.PutAsJsonAsync($"jobs/{scan.JobId}/verify", new VerifyJobRequest(scan.Lease, Prepare: true));
        var plan = Assert.IsType<EncScanPlan>((await ReadAsync<JobLeaseStatus>(verify)).Scan);
        var feature = new EncFeatureChange(Guid.NewGuid().ToString("D"), "DepthArea", plan.ThroughUtc, false, true, ["depthRangeMinimumValue"]);
        var changes = new EncSourceChange(Source, plan.AfterUtc, [], [feature]);
        var route = $"jobs/{scan.JobId}/receipt";
        var batch = new CompleteJobRequest(scan.Lease, Changes: [changes]);
        using var wrongLease = await http.PutAsJsonAsync(route, batch with { Lease = scan.Lease with { LeaseId = Guid.NewGuid() } });
        Assert.Equal(HttpStatusCode.Conflict, wrongLease.StatusCode);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack;"));

        using var mark = await http.PutAsJsonAsync("products/changes-detected?productSpecification=S-101", new[] { Source });
        Assert.Equal(HttpStatusCode.NoContent, mark.StatusCode);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type = 2;"));
        var s101 = (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!;
        var s57 = (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!;
        Assert.Equal(ProductState.ChangesDetected, s101.State);
        Assert.Equal(ProductState.ChangesDetected, s57.State);
        Assert.Equal(EncPackageStatus.ChangesDetected, EncPackageStatusResolver.Resolve(null, s57, s101));
        using var hold = await http.PutAsync($"products/{Source}/hold?productSpecification=S-101", null);
        Assert.Equal(HttpStatusCode.Conflict, hold.StatusCode);
        Assert.False((await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.IsManuallyFrozen);
        using var dryRun = await http.PostAsync(DryRun + "?productSpecification=S-101", null);
        Assert.Equal(HttpStatusCode.Conflict, dryRun.StatusCode);
        using var receipt = await http.PutAsJsonAsync(route, batch);
        Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(receipt)).State);
        using var replay = await http.PutAsJsonAsync(route, batch);
        Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(replay)).State);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type = 2 AND work_key = @Source;", new { Source }));
    }

    /// <summary>The product batch scopes updates to the selected specification and preserves existing candidates.</summary>
    [DpcSqlFact]
    public async Task ProductBatchMarksOnlyEligibleDatasetStates() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db, environment: "Production");
        using var http = OpenClient(api);
        var enc = await db.Workflows.GetOrCreateTrackAsync(Bathymetric, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 3, 5);
        var idle = await db.Workflows.GetOrCreateTrackAsync("102DK00IDLE", ProductSpecification.S102, ExportEngineKind.Hdf5, 2, 0);
        var failed = await db.Workflows.GetOrCreateTrackAsync("102DK00FAIL", ProductSpecification.S102, ExportEngineKind.Hdf5, 2, 0);
        var ready = await db.Workflows.GetOrCreateTrackAsync(Bathymetric, ProductSpecification.S102, ExportEngineKind.Hdf5, 2, 0);
        var held = await db.Workflows.GetOrCreateTrackAsync("102DK00HELD", ProductSpecification.S102, ExportEngineKind.Hdf5, 2, 0);
        var sending = await db.Workflows.GetOrCreateTrackAsync("102DK00SENT", ProductSpecification.S102, ExportEngineKind.Hdf5, 2, 0);
        await db.ExecuteAsync("""
            UPDATE dbo.ProductExportTrack SET state = @Error, candidate_edition = 7, candidate_update = 0 WHERE product_export_track_id = @Failed;
            UPDATE dbo.ProductExportTrack SET state = @Ready, candidate_edition = 3, candidate_update = 0 WHERE product_export_track_id = @ReadyTrack;
            UPDATE dbo.ProductExportTrack SET state = @InTransit WHERE product_export_track_id = @Sending;
            """, new { Error = ProductState.Error, Ready = ProductState.ReadyForDistribution, InTransit = ProductState.InTransit,
                Failed = failed.Id, ReadyTrack = ready.Id, Sending = sending.Id });
        Assert.True(await db.Workflows.SetManualFreezeAsync(held.Id, "test", DateTime.UtcNow));

        const string route = "products/changes-detected?productSpecification=S-102";
        using var invalid = await http.PutAsJsonAsync(route, new[] { idle.DatasetName, "not/a/dataset" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(ProductState.Idle, (await db.Workflows.GetTrackAsync(idle.DatasetName, ProductSpecification.S102))!.State);

        var names = new[] { idle.DatasetName, failed.DatasetName, Bathymetric, held.DatasetName, sending.DatasetName, Source, Bathymetric };
        using var response = await http.PutAsJsonAsync(route, names);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        foreach (var track in new[] { idle, failed, ready })
            Assert.Equal(ProductState.ChangesDetected, (await db.Workflows.GetTrackAsync(track.DatasetName, track.ProductSpecification))!.State);
        Assert.Equal(7, (await db.Workflows.GetTrackAsync(failed.DatasetName, ProductSpecification.S102))!.CandidateEdition);
        Assert.Equal(ProductState.Idle, (await db.Workflows.GetTrackAsync(enc.DatasetName, ProductSpecification.S101))!.State);
        Assert.Equal(3, (await db.Workflows.GetTrackAsync(ready.DatasetName, ProductSpecification.S102))!.CandidateEdition);
        var stillHeld = (await db.Workflows.GetTrackAsync(held.DatasetName, ProductSpecification.S102))!;
        Assert.True(stillHeld.IsManuallyFrozen);
        Assert.Equal(ProductState.Idle, stillHeld.State);
        Assert.Equal(ProductState.InTransit, (await db.Workflows.GetTrackAsync(sending.DatasetName, ProductSpecification.S102))!.State);
        using var repeat = await http.PutAsJsonAsync(route, names);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        Assert.Equal(3, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = @Pending;", new { Pending = ProductState.ChangesDetected }));

        using var export = await http.PostAsync(Export, null);
        Assert.Equal(HttpStatusCode.Conflict, export.StatusCode);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job;"));
    }

    private static async Task<WebApplication> StartApiAsync(DpcSqlDatabase db, IS128Catalogue? catalogue = null, bool simulatePublication = false,
        string environment = "Development") {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddControllers().AddApplicationPart(typeof(ExportController).Assembly);
        builder.Services.AddMemoryCache();
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<CustomExceptionHandler>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, Credentials>("test", _ => { });
        builder.Services.AddAuthorization(policies => {
            foreach (var policy in new[] { "manage", "access", "execute", "distribute" })
                policies.AddPolicy($"productmanager:{policy}", p => p.RequireClaim(ClaimTypes.Role, policy));
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(catalogue ?? DispatchProxy.Create<IS128Catalogue, Catalogue>());
        builder.Services.AddSingleton(db.CreateScheduledJobs());
        builder.Services.AddSingleton(db.ConnectionFactory);
        builder.Services.AddSingleton(db.Workflows);
        builder.Services.AddSingleton<IProductRepository>(db.Workflows);
        builder.Services.AddSingleton<IProductWorkflowRepository>(db.Workflows);
        builder.Services.AddSingleton<IEncPackageRepository>(db.Packages);
        builder.Services.AddSingleton<IDatasetLockService, DatasetLockService>();
        builder.Services.AddSingleton<EncPackageControls>();
        builder.Services.AddSingleton(db.CreateArtifactQuery());
        builder.Services.AddSingleton<EncCatalogueVersionFence>();
        builder.Services.AddSingleton<ScheduledEncWorkflow>();
        builder.Services.AddSingleton<BathymetricSurfaceService>();
        builder.Services.AddSingleton<ScheduledBathymetricWorkflow>();
        builder.Services.AddSingleton<ScheduledPublication>();
        builder.Services.AddSingleton<AcceptedEncPublicationWorkflow>();
        builder.Services.AddSingleton<IValidateOptions<SendToIcEncOptions>, SendToIcEncOptionsValidator>();
        builder.Services.AddOptions<SendToIcEncOptions>().Configure(settings => settings.Mode = simulatePublication ? SendToIcEncMode.Simulation : SendToIcEncMode.Disabled);
        builder.Services.AddSingleton<IEncPackageAcknowledgementRepository, EncPackageAcknowledgementRepository>();
        builder.Services.AddSingleton<IcEncAcknowledgementService>();
        builder.Services.AddSingleton<IcEncDeliveryRepository>();
        var api = builder.Build();
        api.UsePathBase("/pc");
        api.UseExceptionHandler();
        api.UseAuthentication();
        api.UseAuthorization();
        api.MapControllers();
        await api.StartAsync();
        return api;
    }

    private static HttpClient OpenClient(WebApplication api) => new() { BaseAddress = new Uri(api.Urls.Single() + "/pc/") };

    private static async Task<Guid> ReadAcceptedJobAsync(HttpResponseMessage response) {
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await ReadAsync<Admission>(response)).JobId;
    }

    private async Task<ClaimedJob> ClaimAsync(HttpClient client, ScheduledJobType type) {
        using var response = await client.PutAsJsonAsync("jobs/claim", new ClaimJobRequest(_instance, Guid.NewGuid(), type));
        return await ReadAsync<ClaimedJob>(response);
    }

    private static async Task<ScheduledJobState> CompleteSnapshotAsync(HttpClient client, ClaimedJob claim) {
        using var response = await client.PutAsJsonAsync($"jobs/{claim.JobId}/receipt",
            new CompleteJobRequest(claim.Lease, Snapshot: new(claim.Lease, Snapshot, [], [])));
        return (await ReadAsync<JobReceipt>(response)).State;
    }

    private static async Task<byte[]> ReadInputAsync(HttpClient client, ClaimedJob claim) {
        using var response = await client.PostAsJsonAsync($"jobs/{claim.JobId}/input", new JobInputRequest(claim.Lease));
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync();
    }

    private static async Task<ScheduledJobState> SubmitAsync(HttpClient client, ClaimedJob claim, bool? passed, params (string Kind, string Name, byte[] Bytes)[] parts) {
        using var response = await SubmitResultAsync(client, claim, passed, parts);
        return (await ReadAsync<JobReceipt>(response)).State;
    }

    private static async Task<HttpResponseMessage> SubmitResultAsync(HttpClient client, ClaimedJob claim, bool? passed, params (string Kind, string Name, byte[] Bytes)[] parts) {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(claim.Lease.InstanceId.ToString("D")), "instanceId");
        form.Add(new StringContent(claim.Lease.OperationId.ToString("D")), "operationId");
        form.Add(new StringContent(claim.Lease.LeaseId.ToString("D")), "leaseId");
        if (passed.HasValue)
            form.Add(new StringContent(passed.Value.ToString()), "validationPassed");
        foreach (var (kind, name, bytes) in parts)
            form.Add(new ByteArrayContent(bytes), kind, name);
        return await client.PutAsync($"jobs/{claim.JobId}/receipt", form);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response) {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<ArtifactMetadata[]> ArtifactsAsync(HttpClient client, ClaimedJob job) =>
        (await client.GetFromJsonAsync<ArtifactMetadata[]>($"artifact?revisionId={job.EncMember!.RevisionId}"))!;

    private static (int, int, int, int) Version(ClaimedJob job) =>
        (job.EncMember!.PublishedEdition, job.EncMember.PublishedUpdate, job.EncMember.Edition, job.EncMember.Update);

    /// <summary>Creates a structurally valid archive with opaque dataset and catalogue bytes for the HTTP boundary test.</summary>
    /// <param name="job">The reserved member defining the archive root.</param>
    /// <returns>ZIP bytes suitable for testing artifact acceptance without external compilers.</returns>
    private static byte[] ExchangeSet(ClaimedJob job) {
        var plan = job.EncMember!;
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true)) {
            if (plan.Specification == "S101") {
                Write($"S100_ROOT/S-101/DATASET_FILES/{Source}.000", [4]);
                Write("S100_ROOT/CATALOG.SIGN", [1]);
                // Deliberately opaque metadata: the API verifies packaging, not catalogue or cell contents.
                Write("S100_ROOT/CATALOG.XML", "not parsed by the API"u8.ToArray());
            } else {
                Write($"ENC_ROOT/{Mapped}.000", [7]);
            }

            void Write(string path, byte[] data) {
                using var entry = zip.CreateEntry(path).Open();
                entry.Write(data);
            }
        }
        return output.ToArray();
    }

    /// <summary>Provides one synthetic mapping with different published editions for the two members.</summary>
    public class Catalogue : DispatchProxy
    {
        private int _versionReads;
        internal bool Available { get; set; } = true;
        internal int FreshReads { get; private set; }
        internal string MappedName { get; set; } = Mapped;
        /// <summary>Number of cached paired version lookups.</summary>
        public int VersionReads => Volatile.Read(ref _versionReads);
        /// <summary>Published source edition returned by the fake catalogue.</summary>
        public int SourceEdition { get; set; } = 3;

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch {
            "get_IsAvailable" => Available,
            nameof(IS128Catalogue.ElectronicProduct) or nameof(IS128Catalogue.ResolveExportProduct) when Equals(args![0], Mapped) => new ElectronicProduct {
                datasetName = Mapped, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-57" }
            },
            nameof(IS128Catalogue.GetMappedElectronicProducts) when Equals(args![0], Mapped) => new[] { new ElectronicProduct {
                datasetName = Source, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-101" }
            } },
            nameof(IS128Catalogue.ElectronicProduct) or nameof(IS128Catalogue.ResolveExportProduct) when Equals(args![0], Source) => new ElectronicProduct {
                datasetName = Source, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-101" }
            },
            nameof(IS128Catalogue.ResolveExportProduct) => null,
            nameof(IS128Catalogue.ReadMappedEncVersionsAsync) => ReadVersions(),
            nameof(IS128Catalogue.ReadFreshMappedEncVersionsAsync) => ReadFreshVersions(),
            _ => throw new NotSupportedException(targetMethod?.Name)
        };

        /// <summary>Records a version read so the HTTP test can detect redundant catalogue access.</summary>
        /// <returns>Current synthetic source and mapped target versions.</returns>
        private Task<(ElectronicProductVersion?, ElectronicProductVersion?)> ReadVersions() {
            if (!Available)
                throw new CatalogueUnavailableException();
            Interlocked.Increment(ref _versionReads);
            return Task.FromResult<(ElectronicProductVersion?, ElectronicProductVersion?)>((new(Source, SourceEdition, 5), new(MappedName, 6, 2)));
        }

        private Task<(ElectronicProductVersion?, ElectronicProductVersion?)> ReadFreshVersions() {
            FreshReads++;
            return ReadVersions();
        }
    }

    private sealed record Admission(Guid JobId);

    private sealed class Credentials(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() {
            var identity = new ClaimsIdentity([
                new(ClaimTypes.PrimarySid, "S-1-5-21-1-2-3-1001"), new(ClaimTypes.Role, "manage"),
                new(ClaimTypes.Role, "access"), new(ClaimTypes.Role, "execute"), new(ClaimTypes.Role, "distribute")
            ], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
