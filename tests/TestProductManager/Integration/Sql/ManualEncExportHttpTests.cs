using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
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
    private const string Export = "datasets/" + Source + "/exports?productSpecification=S-101";
    private const string Publish = "datasets/" + Source + "/publications?productSpecification=S-101";
    private const string Validate = "datasets/" + Source + "/validations?productSpecification=S-101";
    private const string DryRun = "datasets/" + Source + "/exports/dry-run?productSpecification=S-101";
    private readonly Guid _instance = Guid.NewGuid();

    /// <summary>Verifies exact compiler reservations, automatic SevenCs work, stale lease rejection, and downloadable output.</summary>
    [DpcSqlTheory]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, true)]
    public async Task ManualExportStoresResultsAndValidationOnTheReservedRevision(bool passed, bool simulatePublication, bool expireTransfer, bool partial) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db, simulatePublication: simulatePublication);
        using var http = OpenClient(api);

        using var idle = await http.PostAsync(Export, null);
        Assert.Equal(HttpStatusCode.Conflict, idle.StatusCode);
        using var wrongSpecification = await http.PostAsync($"datasets/{Source}/exports/dry-run?productSpecification=S-57", null);
        Assert.Equal(HttpStatusCode.BadRequest, wrongSpecification.StatusCode);
        using var accepted = await http.PostAsync(DryRun, null);
        var snapshotId = await ReadAcceptedJobAsync(accepted);
        Assert.Equal("/pc/jobs/" + snapshotId, accepted.Headers.Location?.AbsolutePath);
        var queued = await http.GetFromJsonAsync<ScheduledJobStatus>(accepted.Headers.Location);
        Assert.Equal((ScheduledJobType.ExportDataset, ScheduledJobState.Pending), (queued!.JobType, queued.State));
        Assert.Equal(Source, queued.PackageName);
        Assert.Null(queued.DatasetName);
        Assert.Null(queued.RevisionId);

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
        Assert.Null(Assert.Single(listed, job => job.JobId == snapshotId).DatasetName);
        var memberStatus = Assert.Single(listed, job => job.JobId == s57.JobId);
        Assert.Equal((Source, s57.EncMember.PackageId, s57.EncMember.RevisionId, "S-57"),
            (memberStatus.PackageName, memberStatus.PackageId, memberStatus.RevisionId, memberStatus.ProductSpecification));
        var exact = (await http.GetFromJsonAsync<ScheduledJobStatus[]>($"jobs?packageName={Source}&revisionId={s57.EncMember.RevisionId}"))!;
        Assert.Equal(s57.JobId, Assert.Single(exact).JobId);
        Assert.Equal(Source, Assert.Single(listed, job => job.JobId == s101.JobId).DatasetName);
        Assert.Equal(Mapped, Assert.Single(listed, job => job.JobId == s57.JobId).DatasetName);
        Assert.Equal(Encoding.Unicode.GetBytes(Snapshot), await ReadInputAsync(http, s101));
        Assert.Equal(Encoding.Unicode.GetBytes(Snapshot), await ReadInputAsync(http, s57));

        var s57ExchangeSet = ExchangeSet(s57);
        Assert.Equal(ScheduledJobState.Succeeded, await SubmitAsync(http, s57, null, ("ExchangeSet", Mapped + ".zip", s57ExchangeSet)));
        Assert.Equal(ProductState.ReadyForDistribution, (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!.State);
        Assert.DoesNotContain((await http.GetFromJsonAsync<ScheduledJobStatus[]>("jobs"))!, job => job.JobType == ScheduledJobType.ValidateDataset);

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

        var observedSnapshot = ActionSnapshot.Package(s101.EncMember.PackageId, s101.EncMember.RevisionId, s57.EncMember.RevisionId);
        http.DefaultRequestHeaders.Add(ActionSnapshot.Header, observedSnapshot);
        using var alreadyValidating = await http.PostAsync(Validate, null);
        Assert.Equal(HttpStatusCode.Conflict, alreadyValidating.StatusCode);
        using var unsupported = await http.PostAsync($"datasets/{Mapped}/validations?productSpecification=S-57", null);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        using var wrongDataset = await http.PostAsync($"datasets/{Mapped}/validations?productSpecification=S-101", null);
        Assert.Equal(HttpStatusCode.Conflict, wrongDataset.StatusCode);
        var validation = await ClaimAsync(http, ScheduledJobType.ValidateDataset);
        Assert.Equal(Source, (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{validation.JobId}"))!.DatasetName);
        Assert.Equal(1, validation.Attempt);
        Assert.Equal("S101", validation.EncMember!.Specification);
        Assert.Equal(s101.EncMember.RevisionId, validation.EncMember!.RevisionId);
        Assert.Equal(exchangeSet, await ReadInputAsync(http, validation));
        Assert.Equal(3, (await ArtifactsAsync(http, s101)).Length);
        Assert.Equal(ProductState.Validating, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        if (simulatePublication) {
            using var blocked = await http.PostAsJsonAsync(Publish, new PublishPackageRequest(s101.EncMember.PackageId));
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        }

        var validationPath = Validate;
        if (!simulatePublication && passed) {
            var original = validation;
            for (var attempt = 1; attempt <= 3; attempt++) {
                Assert.Equal(original.JobId, validation.JobId);
                Assert.Equal(original.EncMember!.ExchangeSetId, validation.EncMember!.ExchangeSetId);
                var failure = new FailJobRequest(validation.Lease, JobFailureCode.ValidatorUnavailable);
                using var failed = await http.PutAsJsonAsync($"jobs/{validation.JobId}/fail", failure);
                Assert.Equal(attempt == 3 ? ScheduledJobState.Failed : ScheduledJobState.Pending, (await ReadAsync<JobReceipt>(failed)).State);
                if (attempt == 3) break;
                await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc=SYSUTCDATETIME() WHERE job_id=@JobId;", new { validation.JobId });
                validation = await ClaimAsync(http, ScheduledJobType.ValidateDataset);
            }
            using var restricted = OpenClient(api);
            restricted.DefaultRequestHeaders.Add("X-Test-Access-Only", "true");
            using var denied = await restricted.PostAsync(validationPath, null);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var stale = OpenClient(api);
            stale.DefaultRequestHeaders.Add(ActionSnapshot.Header, ActionSnapshot.Package(s101.EncMember.PackageId, Guid.NewGuid(), s57.EncMember.RevisionId));
            using var staleValidation = await stale.PostAsync(validationPath, null);
            Assert.Equal(HttpStatusCode.Conflict, staleValidation.StatusCode);
            using var retry = await http.PostAsync(validationPath, null);
            var recovered = await ReadAcceptedJobAsync(retry);
            using var duplicate = await http.PostAsync(validationPath, null);
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            validation = await ClaimAsync(http, ScheduledJobType.ValidateDataset);
            Assert.Equal(recovered, validation.JobId);
            Assert.NotEqual(original.JobId, recovered);
            Assert.Equal(original.EncMember!.RevisionId, validation.EncMember!.RevisionId);
            Assert.Equal(original.EncMember.ExchangeSetId, validation.EncMember.ExchangeSetId);
            Assert.Equal(exchangeSet, await ReadInputAsync(http, validation));
        }
        var diagnostic = Encoding.UTF8.GetBytes(passed ? "Validation finished." : "One critical finding.");
        Assert.Equal(ScheduledJobState.Succeeded, await SubmitAsync(http, validation, passed, ("ValidationDiagnostic", "cell.vld", diagnostic)));
        Assert.Equal(passed ? ProductState.ReadyForDistribution : ProductState.Error,
            (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        Assert.Equal(ProductState.ReadyForDistribution, (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!.State);
        using var noRetryForVerdict = await http.PostAsync(validationPath, null);
        Assert.Equal(HttpStatusCode.Conflict, noRetryForVerdict.StatusCode);
        using var alreadyValidated = await http.PostAsync(Validate, null);
        Assert.Equal(HttpStatusCode.NotFound, alreadyValidated.StatusCode);

        var files = await ArtifactsAsync(http, s101);
        Assert.Equal(4, files.Length);
        Assert.All(files, f => Assert.Equal(s101.EncMember.RevisionId, f.RevisionId));
        var storedExchangeSet = Assert.Single(files, f => f.Kind == "ExchangeSet");
        Assert.Equal(validation.EncMember.ExchangeSetId, storedExchangeSet.ArtifactId);
        using var reader = OpenClient(api);
        reader.DefaultRequestHeaders.Add("X-Test-Access-Only", "true");
        Assert.NotNull(await reader.GetFromJsonAsync<ArtifactMetadata>($"artifact/{storedExchangeSet.ArtifactId}"));
        Assert.Equal(exchangeSet, await reader.GetByteArrayAsync($"artifact/{storedExchangeSet.ArtifactId}/download"));
        using var forbiddenEdit = await reader.DeleteAsync($"artifact/{storedExchangeSet.ArtifactId}");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenEdit.StatusCode);
        var storedDiagnostic = Assert.Single(files, f => f.Kind == "ValidationDiagnostic");
        Assert.Equal(diagnostic, await http.GetByteArrayAsync($"artifact/{storedDiagnostic.ArtifactId}/download"));

        var attachment = Encoding.UTF8.GetBytes("Reviewed ENC candidate.");
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(attachment), "file", "review.txt");
        using var upload = new HttpRequestMessage(HttpMethod.Post, $"datasets/{Source}/artifacts/supporting-file?productSpecification=S-101") { Content = form };
        upload.Headers.Add("X-Content-SHA256", Convert.ToHexString(SHA256.HashData(attachment)));
        using var uploaded = await http.SendAsync(upload);
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var storedFile = await ReadAsync<ArtifactMetadata>(uploaded);
        Assert.Equal(s101.EncMember.RevisionId, storedFile.RevisionId);

        if (simulatePublication) {
            var cataloguePath = $"catalogue/{Source}?productSpecification=S-101";
            using (var notAccepted = await http.PostAsync(cataloguePath, null))
                Assert.Equal(HttpStatusCode.Conflict, notAccepted.StatusCode);
            var sourceTrack = (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!;
            await db.Workflows.SetStateAsync(sourceTrack.Id, ProductState.InTransit, "test", DateTime.UtcNow);
            using var mixed = await http.PostAsJsonAsync(Publish, new PublishPackageRequest(s101.EncMember.PackageId));
            Assert.Equal(HttpStatusCode.Conflict, mixed.StatusCode);
            using var protectedHold = await http.PutAsync($"products/{Source}/hold?productSpecification=S-101", null);
            Assert.Equal(HttpStatusCode.Conflict, protectedHold.StatusCode);
            using var protectedDiscard = await http.PutAsync($"products/{Source}/discard?productSpecification=S-101", null);
            Assert.Equal(HttpStatusCode.Conflict, protectedDiscard.StatusCode);
            await db.Workflows.SetStateAsync(sourceTrack.Id, ProductState.ReadyForDistribution, "test", DateTime.UtcNow);
            var status = await http.GetFromJsonAsync<ProductCatalogueAPI.Contracts.ResponseTypes.ApiResponse<ProductCatalogueAPI.Contracts.ResponseTypes.Attributes>>(
                $"products/{Source}/status?productSpecification=S-101");
            Assert.Equal(observedSnapshot, status!.Data!.ActionSnapshot);
            Assert.Contains(ProductAction.Publish, status.Data.AvailableActions);
            Assert.Contains(ProductAction.Pause, status.Data.AvailableActions);
            Assert.Contains(ProductAction.Discard, status.Data.AvailableActions);
            using var staleBuild = await http.PostAsJsonAsync(Publish, new PublishPackageRequest(Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Conflict, staleBuild.StatusCode);
            using var mappedHold = await http.PutAsync($"products/{Mapped}/hold?productSpecification=S-57", null);
            Assert.Equal(HttpStatusCode.BadRequest, mappedHold.StatusCode);
            using var pause = await http.PutAsync($"products/{Source}/hold?productSpecification=S-101", null);
            Assert.Equal(HttpStatusCode.NoContent, pause.StatusCode);
            var health = await new ProductCatalogueAPI.Services.Dashboard.SqlDashboardReportingRepository(db.ConnectionFactory)
                .LoadAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), null, default);
            Assert.Equal(2, health.Tracks.Count(t => t.IsManuallyFrozen));
            using var duplicateHold = await http.PutAsync($"products/{Source}/hold?productSpecification=S-101", null);
            Assert.Equal(HttpStatusCode.Conflict, duplicateHold.StatusCode);
            using var paused = await http.PostAsync(Publish, null);
            Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
            using var resume = await http.DeleteAsync($"products/{Source}/hold?productSpecification=S-101");
            Assert.Equal(HttpStatusCode.NoContent, resume.StatusCode);
            using var duplicateRelease = await http.DeleteAsync($"products/{Source}/hold?productSpecification=S-101");
            Assert.Equal(HttpStatusCode.Conflict, duplicateRelease.StatusCode);
            using var stale = OpenClient(api);
            stale.DefaultRequestHeaders.Add(ActionSnapshot.Header, ActionSnapshot.Package(s101.EncMember.PackageId, s101.EncMember.RevisionId, Guid.NewGuid()));
            using var stalePublish = await stale.PostAsync(Publish, null);
            using var staleDiscard = await stale.PutAsync($"products/{Source}/discard?productSpecification=S-101", null);
            Assert.Equal(HttpStatusCode.Conflict, stalePublish.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, staleDiscard.StatusCode);
            var concurrent = await Task.WhenAll(http.PostAsync(Publish, null), http.PostAsync(Publish, null));
            using var publish = Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Accepted);
            using var conflict = Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Conflict);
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
            if (partial) {
                var mixedReceipt = outcome with { Transfers = [new(transfers[0].DeliveryId, true), new(transfers[1].DeliveryId, false)] };
                using var completed = await http.PutAsJsonAsync($"jobs/{publishId}/receipt", mixedReceipt);
                Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(completed)).State);
                var result = (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{publishId}"))!;
                Assert.Equal(ScheduledJobState.Succeeded, result.State);
                Assert.Equal(2, result.Deliveries.Length);
                Assert.Contains(result.Deliveries, d => d.DeliveryId == transfers[0].DeliveryId && d.Status == "Accepted");
                Assert.Contains(result.Deliveries, d => d.DeliveryId == transfers[1].DeliveryId && d.Status == "Uncertain");
                Assert.All(result.Deliveries, d => Assert.Equal("Simulation", d.Mode));
                return;
            }
            if (expireTransfer) {
                await db.ExecuteAsync("UPDATE dbo.Job SET lease_expires_at_utc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE job_id=@Id;", new { Id = publishId });
                Assert.Equal(1, await db.CreateScheduledJobs().RecoverExpiredAsync(default));
                using var late = await http.PutAsJsonAsync($"jobs/{publishId}/receipt", outcome);
                Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
                using var resend = await http.PostAsync(Publish, null);
                Assert.Equal(HttpStatusCode.Conflict, resend.StatusCode);
                Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status='Sending';"));
                Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type=10 AND state=3;"));
                var transfer = transfers[0];
                var spec = transfer.Specification == "S101" ? "S-101" : "S-57";
                var recovery = $"jobs/{publishId}/transfers/{transfer.DeliveryId}/reconcile?datasetName={transfer.DatasetName}&productSpecification={spec}";
                var reset = new TransferResolutionRequest(false, true, "worker-stopped");
                using var readOnly = OpenClient(api);
                readOnly.DefaultRequestHeaders.Add("X-Test-Access-Only", "true");
                using var forbidden = await readOnly.PutAsJsonAsync(recovery, reset);
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
                using var simulatedReceipt = await http.PutAsJsonAsync(recovery, reset with { Received = true });
                Assert.Equal(HttpStatusCode.Conflict, simulatedReceipt.StatusCode);
                using var recovered = await http.PutAsJsonAsync(recovery, reset);
                Assert.Equal(HttpStatusCode.NoContent, recovered.StatusCode);
                using var replayed = await http.PutAsJsonAsync(recovery, reset);
                Assert.Equal(HttpStatusCode.NoContent, replayed.StatusCode);
                Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status='NotDelivered';"));
                Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status='Sending';"));
                return;
            }
            using var receipt = await http.PutAsJsonAsync($"jobs/{publishId}/receipt", outcome);
            Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(receipt)).State);
            Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status = 'Accepted';"));
            var application = await ClaimAsync(http, ScheduledJobType.CatalogueDataset);
            await db.ExecuteAsync("UPDATE dbo.Job SET lease_expires_at_utc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE job_id=@JobId;", new { application.JobId });
            Assert.Equal(1, await db.CreateScheduledJobs().RecoverExpiredAsync(default));
            Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job j JOIN dbo.JobReceipt r ON j.job_id=r.job_id WHERE j.job_id=@JobId AND j.state=0 AND j.available_at_utc>=DATEADD(second,30,r.received_at_utc);", new { application.JobId }));
            await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc=SYSUTCDATETIME() WHERE job_id=@JobId;", new { application.JobId });
            var priorLease = application.Lease;
            application = await ClaimAsync(http, ScheduledJobType.CatalogueDataset);
            Assert.Equal(priorLease.OperationId, application.Lease.OperationId);
            Assert.NotEqual(priorLease.LeaseId, application.Lease.LeaseId);
            Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status='Accepted';"));
            using var bytes = await http.PostAsJsonAsync($"jobs/{application.JobId}/input", new JobInputRequest(application.Lease));
            Assert.Equal(HttpStatusCode.OK, bytes.StatusCode);
            using var archive = new ZipArchive(new MemoryStream(await bytes.Content.ReadAsByteArrayAsync()));
            using var metadata = archive.GetEntry("plan.json")!.Open();
            Assert.Equal(SendToIcEncMode.Simulation, (await System.Text.Json.JsonSerializer.DeserializeAsync<AcceptedEncPublication>(metadata))!.Mode);

            // Even after input download, losing acceptance for either member must block the final write check.
            var peer = (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!;
            await db.Workflows.SetStateAsync(peer.Id, ProductState.InTransit, "test", DateTime.UtcNow);
            using (var blockedWrite = await http.PutAsJsonAsync($"jobs/{application.JobId}/verify", new VerifyJobRequest(application.Lease)))
                Assert.Equal(HttpStatusCode.Conflict, blockedWrite.StatusCode);
            using (var incompletePair = await http.PostAsync(cataloguePath, null))
                Assert.Equal(HttpStatusCode.Conflict, incompletePair.StatusCode);
            await db.Workflows.SetStateAsync(peer.Id, ProductState.AcceptedForDistribution, "test", DateTime.UtcNow);
            using (var verified = await http.PutAsJsonAsync($"jobs/{application.JobId}/verify", new VerifyJobRequest(application.Lease)))
                Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
            using var terminal = await http.PutAsJsonAsync($"jobs/{application.JobId}/fail",
                new FailJobRequest(application.Lease, JobFailureCode.ExecutionNotImplemented));
            Assert.Equal(ScheduledJobState.Failed, (await ReadAsync<JobReceipt>(terminal)).State);
            using var legacyBody = await http.PostAsJsonAsync(cataloguePath, new PublishPackageRequest(s101.EncMember.PackageId));
            Assert.Equal(HttpStatusCode.BadRequest, legacyBody.StatusCode);
            using var staleCatalogue = await stale.PostAsync(cataloguePath, null);
            Assert.Equal(HttpStatusCode.Conflict, staleCatalogue.StatusCode);
            using var catalogueDataset = await http.PostAsync(cataloguePath, null);
            var newJobId = await ReadAcceptedJobAsync(catalogueDataset);
            Assert.Equal("/pc/jobs/" + newJobId, catalogueDataset.Headers.Location?.AbsolutePath);
            using var repeat = await http.PostAsync(cataloguePath, null);
            Assert.Equal(newJobId, await ReadAcceptedJobAsync(repeat));
            var newApplication = await ClaimAsync(http, ScheduledJobType.CatalogueDataset);
            Assert.Equal(newJobId, newApplication.JobId);
            Assert.NotEqual(application.JobId, newJobId);
            Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status='Accepted';"));
        }
    }

    /// <summary>Rejects direct S-57 recovery, ambiguous identities and callers without the original package permissions.</summary>
    [DpcSqlFact]
    public async Task CatalogueDatasetEnforcesTheDatasetContract() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db);
        using var http = OpenClient(api);
        var path = $"catalogue/{Source}";
        using var missing = await http.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var unsupported = await http.PostAsync(path + "?productSpecification=S-122", null);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        using var invalid = await http.PostAsync(path + "?productSpecification=invalid", null);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var mapped = await http.PostAsync($"catalogue/{Mapped}?productSpecification=S-57", null);
        Assert.Equal(HttpStatusCode.BadRequest, mapped.StatusCode);
        using var standalone = await http.PostAsJsonAsync($"catalogue/{Bathymetric}?productSpecification=S-102",
            new PublishPackageRequest(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, standalone.StatusCode);
        using var removed = await http.PostAsync($"packages/{Source}/registration/retry", null);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        http.DefaultRequestHeaders.Add("X-Test-Manage-Only", "true");
        using var denied = await http.PostAsync(path + "?productSpecification=S-101", null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job;"));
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
        var superseded = (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{member.JobId}"))!;
        Assert.Equal(ScheduledJobState.Superseded, superseded.State);
        Assert.Equal(JobFailureCode.VersionConflict, superseded.LastFailure);
    }

    /// <summary>An S-57 member name cannot be used as the name of its ENC package.</summary>
    [DpcSqlFact]
    public async Task PackageRouteRejectsS57MemberAlias() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db);
        using var http = OpenClient(api);
        using var response = await http.PostAsync($"datasets/{Mapped}/exports/dry-run?productSpecification=S-101", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job;"));
    }

    /// <summary>Coalesces active requests, but starts a fresh job after a terminal export failure.</summary>
    [DpcSqlFact]
    public async Task DeterministicExportFailureRequiresNewRequest() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db);
        using var http = OpenClient(api);
        using var initial = await http.PostAsync(DryRun, null);
        var snapshotId = await ReadAcceptedJobAsync(initial);
        using var duplicate = await http.PostAsync(DryRun, null);
        Assert.Equal(snapshotId, await ReadAcceptedJobAsync(duplicate));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE work_key = @Source AND job_type = 2 AND revision_id IS NULL;", new { Source }));
        var snapshot = await ClaimAsync(http, ScheduledJobType.ExportDataset);
        Assert.Equal(snapshotId, snapshot.JobId);
        using var failed = await http.PutAsJsonAsync($"jobs/{snapshotId}/fail", new FailJobRequest(snapshot.Lease, JobFailureCode.InvalidSource));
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
            using var failure = await http.PutAsJsonAsync($"jobs/{claim.JobId}/fail", new FailJobRequest(claim.Lease, JobFailureCode.ProductionFailed));
            Assert.Equal(ScheduledJobState.Failed, (await ReadAsync<JobReceipt>(failure)).State);
        }
        using var noCompilerRetry = await http.PutAsJsonAsync("jobs/claim", new ClaimJobRequest(_instance, Guid.NewGuid(), ScheduledJobType.ExportDataset));
        Assert.Equal(HttpStatusCode.NoContent, noCompilerRetry.StatusCode);
        using var afterCompilerFailure = await http.PostAsync(DryRun, null);
        Assert.NotEqual(nextId, await ReadAcceptedJobAsync(afterCompilerFailure));
    }

    /// <summary>External acknowledgement and recovery use the distribution policy, even with no active transport profile.</summary>
    [DpcSqlFact]
    public async Task DistributionEvidenceRoutesRequireDistributionAuthorizationWhenDisabled() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db);
        using var http = OpenClient(api);
        using var readOnly = OpenClient(api);
        readOnly.DefaultRequestHeaders.Add("X-Test-Access-Only", "true");
        var acknowledgement = new DeliveryDecisionRequest(Guid.NewGuid(), 4, 0, "Accepted", "verified-notice", null);
        var route = $"datasets/{Source}/publications/acknowledge?productSpecification=S-101";
        using var denied = await readOnly.PutAsJsonAsync(route, acknowledgement);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var unknown = await http.PutAsJsonAsync(route, acknowledgement);
        Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode);
        using var synthetic = await http.PutAsJsonAsync(route, acknowledgement with { NoticeReference = "SIMULATION-fake" });
        Assert.Equal(HttpStatusCode.BadRequest, synthetic.StatusCode);
        using var deniedSend = await readOnly.PostAsync(Publish, null);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSend.StatusCode);
        using var unavailableSend = await http.PostAsync(Publish, null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableSend.StatusCode);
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

    /// <summary>The detector receipt marks both ENC tracks and queues one export, even when the receipt is retried.</summary>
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

        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type = 2;"));
        using var receipt = await http.PutAsJsonAsync(route, batch);
        Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(receipt)).State);
        var s101 = (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!;
        var s57 = (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!;
        Assert.Equal(ProductState.ChangesDetected, s101.State);
        Assert.Equal(ProductState.ChangesDetected, s57.State);
        Assert.Equal(EncPackageStatus.ChangesDetected, EncPackageStatusResolver.Resolve(null, s57, s101));
        using var hold = await http.PutAsync($"products/{Source}/hold?productSpecification=S-101", null);
        Assert.Equal(HttpStatusCode.Conflict, hold.StatusCode);
        Assert.False((await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.IsManuallyFrozen);
        using var dryRun = await http.PostAsync(DryRun, null);
        Assert.Equal(HttpStatusCode.Conflict, dryRun.StatusCode);
        using var replay = await http.PutAsJsonAsync(route, batch);
        Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(replay)).State);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type = 2 AND work_key = @Source;", new { Source }));
    }

    [DpcSqlFact]
    public async Task SurfaceHoldRequiresFreshMetadataOnlyWhenCreatingTheTrack() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var catalogue = DispatchProxy.Create<IS128Catalogue, Catalogue>();
        var observed = (Catalogue)(object)catalogue;
        observed.BathymetricEdition = 0;
        observed.FreshSurfaceEdition = -1;
        await using var api = await StartApiAsync(db, catalogue);
        using var http = OpenClient(api);
        var route = $"products/{Bathymetric}/hold?productSpecification=S-102";
        using var stale = await http.PutAsync(route, null);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Null(await db.Workflows.GetTrackAsync(Bathymetric, ProductSpecification.S102));
        observed.FreshSurfaceEdition = 0;
        using var hold = await http.PutAsync(route, null);
        Assert.Equal(HttpStatusCode.NoContent, hold.StatusCode);
        observed.FreshSurfaceEdition = -1;
        using var repeat = await http.PutAsync(route, null);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        using var release = await http.DeleteAsync(route);
        Assert.Equal(HttpStatusCode.NoContent, release.StatusCode);
        Assert.False((await db.Workflows.GetTrackAsync(Bathymetric, ProductSpecification.S102))!.IsManuallyFrozen);
    }

    /// <summary>An S-102 job reports a dataset target without creating or selecting an ENC package.</summary>
    [DpcSqlFact]
    public async Task BathymetricExportUsesTheStandaloneDatasetRoute() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db);
        using var http = OpenClient(api);
        var path = $"datasets/{Bathymetric}/exports";
        using var missing = await http.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var previousRoute = await http.PostAsync($"datasets/S-102/{Bathymetric}/exports", null);
        Assert.Equal(HttpStatusCode.NotFound, previousRoute.StatusCode);
        using var idle = await http.PostAsync(path + "?productSpecification=S-102", null);
        Assert.Equal(HttpStatusCode.Conflict, idle.StatusCode);
        using var package = await http.PostAsync($"datasets/{Bathymetric}/exports/dry-run?productSpecification=S-101", null);
        Assert.Equal(HttpStatusCode.NotFound, package.StatusCode);
        using var dryRun = await http.PostAsync(path + "/dry-run?productSpecification=S-102", null);
        var id = await ReadAcceptedJobAsync(dryRun);
        var job = (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{id}"))!;
        using var blockedHold = await http.PutAsync($"products/{Bathymetric}/hold?productSpecification=S-102", null);
        Assert.Equal(HttpStatusCode.Conflict, blockedHold.StatusCode);
        Assert.Equal(ScheduledJobType.ExportBathymetricSurface, job.JobType);
        Assert.Equal("S-102", job.ProductSpecification);
        Assert.Equal(Bathymetric, job.DatasetName);
        Assert.Null(job.PackageName);
        Assert.Null(job.PackageId);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.EncPackage;"));
    }

    /// <summary>A dataset name selects the current validated S-102 candidate and pins its revision in the queue.</summary>
    [DpcSqlFact]
    public async Task BathymetricPublicationResolvesTheCurrentCandidateByName() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await using var api = await StartApiAsync(db, simulatePublication: true);
        using var http = OpenClient(api);
        var path = $"datasets/{Bathymetric}/publications?productSpecification=S-102";

        using var missingCandidate = await http.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Conflict, missingCandidate.StatusCode);

        var track = await db.Workflows.GetOrCreateTrackAsync(Bathymetric, ProductSpecification.S102, ExportEngineKind.Hdf5, 2, 0);
        await db.ExecuteAsync("""
            UPDATE dbo.ProductExportTrack SET state = @Ready, candidate_edition = 3, candidate_update = 0
            WHERE product_export_track_id = @Id;
            """, new { Ready = ProductState.ReadyForDistribution, track.Id });
        var revisionId = await db.Workflows.AddRevisionAsync(new(track.Id, ExportRevisionType.NewEdition, 3, 0,
            "", null, "test producer", DateTime.UtcNow));
        await db.Workflows.AddArtifactAsync(new ProductArtifactWrite(track.Id, revisionId, ProductArtifactKind.ExchangeSet,
            "bathy.zip", "application/zip", [1], DateTime.UtcNow));

        using var queued = await http.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Conflict, queued.StatusCode); // Legacy candidate has no trusted validation evidence.
    }

    /// <summary>Exercises the leased external producer, simulated handoff and recovery through the real HTTP API.</summary>
    [DpcSqlFact]
    public async Task BathymetricProducerAndRegistrationUseExactStandaloneCandidate() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var catalogue = DispatchProxy.Create<IS128Catalogue, Catalogue>();
        var observed = (Catalogue)catalogue;
        await using var api = await StartApiAsync(db, catalogue, simulatePublication: true, validation: new TestBathymetricValidationVerifier());
        using var http = OpenClient(api);
        var baseline = await ScanBathymetryAsync(http, []);
        var scan = await ScanBathymetryAsync(http, [Bathymetric]);
        Assert.Equal(baseline.ThroughUtc, scan.AfterUtc);
        var producer = await ClaimAsync(http, ScheduledJobType.ExportBathymetricSurface);
        var plan = await PrepareBathymetryAsync(http, producer);
        Assert.Equal(new BathymetricExportPlan(Bathymetric, 2, 3, scan.ThroughUtc), plan);
        using (var renewal = await http.PutAsJsonAsync($"jobs/{producer.JobId}/verify", new VerifyJobRequest(producer.Lease, Renew: true)))
            Assert.Equal(HttpStatusCode.OK, renewal.StatusCode);
        using var zip = BathymetricWorkflowSqlTests.ExchangeSet(plan.Edition);
        var exchange = zip.ToArray();
        var report = TestBathymetricValidationVerifier.Report(exchange);
        using (var incomplete = await SubmitResultAsync(http, producer, true, ("exchangeSet", "test.zip", exchange)))
            Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        using (var mismatched = await SubmitResultAsync(http, producer, true, ("exchangeSet", "test.zip", exchange), ("validationReport", "validation.vld", [1])))
            Assert.Equal(HttpStatusCode.BadRequest, mismatched.StatusCode);
        var stale = producer with { Lease = producer.Lease with { LeaseId = Guid.NewGuid() } };
        using (var conflict = await SubmitResultAsync(http, stale, true, ("exchangeSet", "test.zip", exchange), ("validationReport", "validation.vld", report)))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(ScheduledJobState.Succeeded, await SubmitAsync(http, producer, true, ("exchangeSet", "test.zip", exchange), ("validationReport", "validation.vld", report)));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductRevision;"));
        var retryPath = $"catalogue/{Bathymetric}?productSpecification=S-102";
        using (var notAccepted = await http.PostAsync(retryPath, null))
            Assert.Equal(HttpStatusCode.Conflict, notAccepted.StatusCode);
        var publicationPath = $"datasets/{Bathymetric}/publications?productSpecification=S-102";
        using (var missingSnapshot = await http.PostAsync(publicationPath, null))
            Assert.Equal(HttpStatusCode.Conflict, missingSnapshot.StatusCode);
        using var obsolete = OpenClient(api);
        obsolete.DefaultRequestHeaders.Add(ActionSnapshot.Header, ActionSnapshot.Dataset(Guid.NewGuid()));
        using (var replaced = await obsolete.PostAsync(publicationPath, null))
            Assert.Equal(HttpStatusCode.Conflict, replaced.StatusCode);
        var surface = await http.GetFromJsonAsync<ProductCatalogueAPI.Contracts.ResponseTypes.ApiResponse<ExternalProductExportResponse>>(
            $"products/{Bathymetric}/status?productSpecification=S-102");
        Assert.Contains(ProductAction.Publish, surface!.Data!.AvailableActions);
        Assert.Equal(ActionSnapshot.Dataset(producer.JobId), surface.Data.ActionSnapshot);
        http.DefaultRequestHeaders.Add(ActionSnapshot.Header, surface.Data.ActionSnapshot);
        using var publish = await http.PostAsync(publicationPath, null);
        var publishId = await ReadAcceptedJobAsync(publish);
        var publication = await ClaimAsync(http, ScheduledJobType.PublishBathymetricSurface);
        Assert.Equal(publishId, publication.JobId);
        using var prepared = await http.PutAsJsonAsync($"jobs/{publishId}/verify", new VerifyJobRequest(publication.Lease, Prepare: true));
        var transfer = Assert.Single((await ReadAsync<JobLeaseStatus>(prepared)).Publication!);
        using (var input = await http.PostAsJsonAsync($"jobs/{publishId}/input", new JobInputRequest(publication.Lease, transfer.DeliveryId)))
            Assert.Equal(exchange, await input.Content.ReadAsByteArrayAsync());
        using (var receipt = await http.PutAsJsonAsync($"jobs/{publishId}/receipt", new CompleteJobRequest(publication.Lease, Transfers: [new(transfer.DeliveryId, true)])))
            Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(receipt)).State);
        Assert.Equal(ProductState.AcceptedForDistribution, (await db.Workflows.GetTrackAsync(Bathymetric, ProductSpecification.S102))!.State);
        var application = await ClaimAsync(http, ScheduledJobType.CatalogueDataset);
        var appStatus = (await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{application.JobId}"))!;
        Assert.Equal("S-102", appStatus.ProductSpecification);
        Assert.Equal(Bathymetric, appStatus.DatasetName);
        Assert.Equal(producer.JobId, appStatus.RevisionId);
        Assert.Null(appStatus.PackageId);
        using (var active = await http.PostAsync(retryPath, null)) Assert.Equal(application.JobId, await ReadAcceptedJobAsync(active));
        var evidence = Assert.Single((await http.GetFromJsonAsync<ScheduledJobStatus>($"jobs/{publishId}"))!.Deliveries);
        Assert.Equal((producer.JobId, transfer.DeliveryId, "Accepted", "Simulation"),
            (evidence.RevisionId, evidence.DeliveryId, evidence.Status, evidence.Mode));
        using (var staleCatalogue = await obsolete.PostAsync(retryPath, null))
            Assert.Equal(HttpStatusCode.Conflict, staleCatalogue.StatusCode);
        using (var failure = await http.PutAsJsonAsync($"jobs/{application.JobId}/fail", new FailJobRequest(application.Lease, JobFailureCode.ExecutionNotImplemented)))
            Assert.Equal(ScheduledJobState.Failed, (await ReadAsync<JobReceipt>(failure)).State);
        using (var readOnly = OpenClient(api)) {
            readOnly.DefaultRequestHeaders.Add("X-Test-Access-Only", "true");
            using var forbidden = await readOnly.PostAsync(retryPath, null);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        using var retry = await http.PostAsync(retryPath, null);
        var retryId = await ReadAcceptedJobAsync(retry);
        var retryApplication = await ClaimAsync(http, ScheduledJobType.CatalogueDataset);
        Assert.Equal(retryId, retryApplication.JobId);
        using var bundleResponse = await http.PostAsJsonAsync($"jobs/{retryId}/input", new JobInputRequest(retryApplication.Lease));
        bundleResponse.EnsureSuccessStatusCode();
        using var bundle = new ZipArchive(new MemoryStream(await bundleResponse.Content.ReadAsByteArrayAsync()));
        await using var metadata = bundle.GetEntry("bathymetric-plan.json")!.Open();
        var applicationPlan = (await System.Text.Json.JsonSerializer.DeserializeAsync<AcceptedBathymetricPublication>(metadata))!;
        Assert.Equal(producer.JobId, applicationPlan.RevisionId);
        Assert.Equal(transfer.DeliveryId, applicationPlan.DeliveryId);
        Assert.Equal(plan.ThroughUtc, applicationPlan.ThroughUtc);
        var newer = await ScanBathymetryAsync(http, [Bathymetric]);
        // Simulation completes without an authoritative marker or version change.
        Assert.Equal(SendToIcEncMode.Simulation, applicationPlan.Mode);
        Assert.Null(observed.BathymetricMarker);
        for (var attempt = 0; attempt < 2; attempt++) {
            using var receipt = await http.PutAsJsonAsync($"jobs/{retryId}/receipt", new CompleteJobRequest(retryApplication.Lease));
            Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(receipt)).State);
        }
        var track = (await db.Workflows.GetTrackAsync(Bathymetric, ProductSpecification.S102))!;
        Assert.Equal(ProductState.Idle, track.State);
        Assert.Equal(2, track.PublishedEdition);
        Assert.Equal(2, observed.BathymetricEdition);
        using var completedCatalogue = await http.PostAsync(retryPath, null);
        Assert.Equal(HttpStatusCode.NoContent, completedCatalogue.StatusCode);
        Assert.Null(track.CandidateEdition);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductDelivery WHERE status = 'Accepted';"));
        Assert.Equal(newer.ThroughUtc.UtcDateTime, await db.QueryAsync<DateTime>("SELECT last_successful_run_utc FROM dbo.JobRunState WHERE job_name = 'DetectBathymetricSurfaceChanges/102DK00TEST';"));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.EncPackage;"));
        await ScanBathymetryAsync(http, []);
        var next = await ClaimAsync(http, ScheduledJobType.ExportBathymetricSurface);
        Assert.Equal(new BathymetricExportPlan(Bathymetric, 3, 4, newer.ThroughUtc), await PrepareBathymetryAsync(http, next));
    }

    /// <summary>Exercises one historical scan receipt through the real HTTP routes.</summary>
    private async Task<BathymetricScanPlan> ScanBathymetryAsync(HttpClient http, string[] datasets) {
        using var tick = await http.PostAsJsonAsync("jobs", new EnqueueRecurringJob(Guid.NewGuid(), ScheduledJobType.DetectBathymetricSurfaceChanges));
        var id = await ReadAcceptedJobAsync(tick);
        var scan = await ClaimAsync(http, ScheduledJobType.DetectBathymetricSurfaceChanges);
        Assert.Equal(id, scan.JobId);
        using var prepared = await http.PutAsJsonAsync($"jobs/{id}/verify", new VerifyJobRequest(scan.Lease, Prepare: true));
        var plan = (await ReadAsync<JobLeaseStatus>(prepared)).BathymetricScan!;
        using var receipt = await http.PutAsJsonAsync($"jobs/{id}/receipt", new CompleteJobRequest(scan.Lease, BathymetricChanges: datasets));
        Assert.Equal(ScheduledJobState.Succeeded, (await ReadAsync<JobReceipt>(receipt)).State);
        return plan;
    }

    /// <summary>Obtains the immutable standalone producer reservation.</summary>
    private static async Task<BathymetricExportPlan> PrepareBathymetryAsync(HttpClient http, ClaimedJob producer) {
        using var prepared = await http.PutAsJsonAsync($"jobs/{producer.JobId}/verify", new VerifyJobRequest(producer.Lease, Prepare: true));
        return (await ReadAsync<JobLeaseStatus>(prepared)).BathymetricExport!;
    }

    private static async Task<WebApplication> StartApiAsync(DpcSqlDatabase db, IS128Catalogue? catalogue = null, bool simulatePublication = false,
        string environment = "Development", IBathymetricValidationVerifier? validation = null) {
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
        builder.Services.AddSingleton<CandidateDiscard>();
        builder.Services.AddScoped<ProductActionService>();
        builder.Services.AddSingleton(db.CreateArtifactQuery());
        builder.Services.AddSingleton<EncCatalogueVersionFence>();
        builder.Services.AddSingleton<ScheduledEncWorkflow>();
        builder.Services.AddSingleton<BathymetricSurfaceService>();
        builder.Services.AddSingleton<ScheduledBathymetricWorkflow>();
        builder.Services.AddSingleton<ScheduledPublication>();
        builder.Services.AddSingleton<AcceptedEncPublicationWorkflow>();
        builder.Services.AddSingleton<AcceptedBathymetricPublicationWorkflow>();
        if (validation is not null) builder.Services.AddSingleton<IBathymetricValidationVerifier>(validation);
        builder.Services.AddSingleton<IValidateOptions<SendToIcEncOptions>, SendToIcEncOptionsValidator>();
        var mode = simulatePublication ? SendToIcEncMode.Simulation : SendToIcEncMode.Disabled;
        builder.Services.AddOptions<SendToIcEncOptions>().Configure(settings => settings.Mode = mode);
        builder.Services.AddOptions<SendToIcEncOptions>(SendToIcEncOptions.BathymetricSectionName).Configure(settings => settings.Mode = mode);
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
        internal int? FreshSurfaceEdition { get; set; }
        internal int BathymetricEdition { get; set; } = 2;
        internal BathymetricRegistrationIdentity? BathymetricMarker { get; set; }

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch {
            "get_IsAvailable" => Available,
            nameof(IS128Catalogue.ElectronicProduct) or nameof(IS128Catalogue.ResolveExportProduct) when Equals(args![0], Mapped) => new ElectronicProduct {
                datasetName = Mapped, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-57" }
            },
            nameof(IS128Catalogue.GetMappedElectronicProducts) when Equals(args![0], Source) => new[] { new ElectronicProduct {
                datasetName = Mapped, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-57" }
            } },
            nameof(IS128Catalogue.GetMappedElectronicProducts) when Equals(args![0], Mapped) => new[] { new ElectronicProduct {
                datasetName = Source, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-101" }
            } },
            nameof(IS128Catalogue.ElectronicProduct) or nameof(IS128Catalogue.ResolveExportProduct) when Equals(args![0], Source) => new ElectronicProduct {
                datasetName = Source, productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-101" }
            },
            nameof(IS128Catalogue.ElectronicProduct) when Equals(args![0], Bathymetric) => new ElectronicProduct {
                datasetName = Bathymetric, editionNumber = BathymetricEdition, updateNumber = 0,
                productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = "S-102" }
            },
            nameof(IS128Catalogue.ResolveExportProduct) or nameof(IS128Catalogue.ElectronicProduct) => null,
            nameof(IS128Catalogue.ReadFreshElectronicProductVersionAsync) when Equals(args![0], Bathymetric) =>
                Task.FromResult<ElectronicProductVersion?>(new(Bathymetric, FreshSurfaceEdition ?? BathymetricEdition, 0)),
            nameof(IS128Catalogue.ReadElectronicProductVersionAsync) when Equals(args![0], Bathymetric) =>
                Task.FromResult<ElectronicProductVersion?>(new(Bathymetric, BathymetricEdition, 0)),
            nameof(IS128Catalogue.HasBathymetricRegistrationAsync) => Task.FromResult(BathymetricMarker is not null && Equals(args![0], BathymetricMarker) && BathymetricEdition == BathymetricMarker.Edition),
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
            var claims = new List<Claim> { new(ClaimTypes.PrimarySid, "S-1-5-21-1-2-3-1001") };
            if (Request.Headers.ContainsKey("X-Test-Manage-Only"))
                claims.Add(new(ClaimTypes.Role, "manage"));
            else
                claims.Add(new(ClaimTypes.Role, "access"));
            if (!Request.Headers.ContainsKey("X-Test-Access-Only") && !Request.Headers.ContainsKey("X-Test-Manage-Only"))
                claims.AddRange([new(ClaimTypes.Role, "manage"), new(ClaimTypes.Role, "execute"), new(ClaimTypes.Role, "distribute")]);
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
