using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Mcp;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Eventuous;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class JobStatusEndpointTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    private const string Actor = @"PROD\B100002";
    private const string OriginalDetailPoints = """{"points":[[12.25,55.25],[12.75,55.75]],"spatialReference":{"wkid":4326}}""";
    private const string DistantDetailPoints = """{"points":[[7.25,55.25],[7.75,55.75]],"spatialReference":{"wkid":4326}}""";

    [Fact]
    public async Task Workspace_reads_and_committed_receipts_agree_even_when_another_user_owns_the_workspace() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var sibling = await this.WorkspaceAsync(pipeline.Id, Geometry, "Sibling");
        var first = await this.PackageAsync();
        var second = await this.PackageAsync();
        await this.Bind(first.Id, pipeline.Id);
        await this.Bind(second.Id, pipeline.Id);
        var members = Members(pipeline.Id, workspace.Id);
        await this.WaitForCount(members, 2);
        var firstPage = await this.ReadPage(members + "?pageSize=1");
        var secondPage = await this.ReadPage(members + "?pageSize=1&page=2");
        Assert.Equal(2, firstPage.TotalCount);
        Assert.Equal(2, secondPage.TotalCount);
        var row = Assert.Single(secondPage.Items);
        Assert.NotEqual(row.PackageId, Assert.Single(firstPage.Items).PackageId);
        using var wire = JsonDocument.Parse(await this.Client.GetStringAsync(members + "?pageSize=1&page=2"));
        var initial = wire.RootElement.GetProperty("items")[0].GetProperty("jobStatus");
        Assert.Equal("open", initial.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("updatedAtUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("updatedBy").ValueKind);
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("compilationEventId").ValueKind);
        Assert.False(string.IsNullOrEmpty(row.JobStatus.Revision));
        var siblingBefore = (await this.ReadPage(Members(pipeline.Id, sibling.Id))).Items.Single(item => item.PackageId == row.PackageId).JobStatus;
        Assert.NotEqual(row.JobStatus.Revision, siblingBefore.Revision);

        this.User(@"PROD\B100001");
        using var claim = await this.Client.PostAsJsonAsync($"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock", new { expectedOwner = (string?)null });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        this.User(Actor);
        var path = Status(members, row.PackageId);
        var untouched = await this.Write(path, "open", row.JobStatus.Revision);
        Assert.False(untouched.Changed);
        Assert.Equal(row.JobStatus, ToReadStatus(untouched));
        var written = await this.Write(path, "done", row.JobStatus.Revision);
        Assert.True(written.Changed);
        Assert.Equal(Actor, written.UpdatedBy);
        Assert.NotNull(written.UpdatedAtUtc);
        Assert.Equal(written with { Changed = false }, await this.Write(path, "done", written.Revision));
        await this.ExpectConflict(path, "done", row.JobStatus.Revision, "jobStatusRevisionConflict");
        Assert.Equal(siblingBefore, (await this.ReadPage(Members(pipeline.Id, sibling.Id))).Items.Single(item => item.PackageId == row.PackageId).JobStatus);

        var latest = Assert.Single((await this.ReadPage(members + "?pageSize=1&page=2")).Items);
        Assert.Equal(ToReadStatus(written), latest.JobStatus);
        var overview = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/overview"))!;
        var overviewMember = overview.Items.Single(item => item.Workspace.Id == workspace.Id).Packages!.Items.Single(item => item.PackageId == row.PackageId);
        var mcp = new CatalogueReadTools(this.App.Services.GetRequiredService<IDataCatalogueReadService>(),
            new HttpContextAccessor(), NullLogger<CatalogueReadTools>.Instance);
        var toolMember = Assert.Single((await mcp.ListWorkspacePackages(pipeline.Id, workspace.Id, default, page: 2, pageSize: 1)).Items);
        Assert.Equal((row.PackageId, row.ShortId), (overviewMember.PackageId, overviewMember.ShortId));
        Assert.Equal((row.PackageId, row.ShortId), (toolMember.PackageId, toolMember.ShortId));
        Assert.Equal(latest.JobStatus, overviewMember.JobStatus);
        Assert.Equal(latest.JobStatus, toolMember.JobStatus);
        Assert.Equal(latest.Aoi.GetRawText(), overviewMember.Aoi.GetRawText());
        Assert.Equal(latest.Aoi.GetRawText(), toolMember.Aoi.GetRawText());

        var history = $"/v1/packages/{row.PackageId}/history";
        using var duplicate = await this.Client.GetAsync(history + "?contractVersion=4&contractVersion=4");
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        using var padded = await this.Client.GetAsync(history + "?contractVersion=04");
        Assert.Equal(HttpStatusCode.BadRequest, padded.StatusCode);
        var v4 = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(history + "?contractVersion=4"))!;
        var change = Assert.Single(v4.Items, item => item.EventType == "jobStatusChanged");
        Assert.Equal(workspace.Id, change.JobStatusChange!.WorkspaceId);
        Assert.Equal("open", change.JobStatusChange.Before);
        Assert.Equal("done", change.JobStatusChange.After);
        Assert.Equal(change.Id, written.CompilationEventId);
        Assert.Equal(written.UpdatedAtUtc, change.OccurredAtUtc);
        Assert.Equal(Actor, change.Actor);
        Assert.Contains(v4.Items, item => item.Id == change.JobStatusChange.AssignmentRoundId && item.EventType == "pipelineAssigned");
        using var old = await this.Client.GetAsync(history + $"?contractVersion=3&before={change.Id}");
        Assert.Equal(HttpStatusCode.Conflict, old.StatusCode);
        Assert.Equal("historyContractUpgradeRequired", await Reason(old));
    }

    [Fact]
    public async Task Status_validates_its_context_body_and_authorization() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var otherPipeline = await this.PipelineAsync();
        var package = await this.PackageAsync();
        var members = Members(pipeline.Id, workspace.Id);
        var path = Status(members, package.Id);
        var shapedToken = new string('A', 64);
        await this.ExpectConflict(path, "done", shapedToken, "jobMembershipChanged");
        await this.Bind(package.Id, pipeline.Id);
        await this.WaitForCount(members, 1);
        var revision = Assert.Single((await this.ReadPage(members)).Items).JobStatus.Revision;

        object[] invalid = [
            new { status = "Done", expectedRevision = revision },
            new { status = 1, expectedRevision = revision },
            new { status = "done", expectedRevision = "bad" },
            new { expectedRevision = revision },
            new { status = "done" },
            new { status = "done", expectedRevision = revision, actor = "spoofed" },
        ];
        foreach (var request in invalid) {
            using var response = await this.Client.PutAsJsonAsync(path, request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        var valid = new { status = "done", expectedRevision = revision };
        using var missing = await this.Client.PutAsJsonAsync(Status(members, "unknown"), valid);
        using var wrongPipeline = await this.Client.PutAsJsonAsync(Status(Members(otherPipeline.Id, workspace.Id), package.Id), valid);
        using var malformedWorkspace = await this.Client.PutAsJsonAsync(Status(Members(pipeline.Id, "wrong"), package.Id), valid);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongPipeline.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformedWorkspace.StatusCode);

        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var forbidden = await this.Client.PutAsJsonAsync(path, valid);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        this.Client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var unauthorized = await this.Client.PutAsJsonAsync(path, valid);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        this.User(Actor);
        Assert.Equal(revision, Assert.Single((await this.ReadPage(members)).Items).JobStatus.Revision);
        Assert.True((await this.Write(path, "done", revision)).Changed);
    }

    [Fact]
    public async Task Editor_changes_preserve_approval_and_history_v5_retains_all_editor_evidence() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync(category: "GeneralSubmission");
        await this.Bind(package.Id, pipeline.Id);
        var membership = Members(pipeline.Id, workspace.Id);
        await this.WaitForCount(membership, 1);
        var path = $"/v1/packages/{package.Id}";
        var editQuery = path + "?includeEditContext=true&contractVersion=2";
        var first = (await this.Client.GetFromJsonAsync<PackageResponse>(editQuery))!.EditContext!.EditRevision!;
        var status = await this.Write(Status(membership, package.Id), "noUpdate",
            Assert.Single((await this.ReadPage(membership)).Items).JobStatus.Revision);
        var approved = await this.Review($"{membership}/{package.Id}/qc", "approve", status.Revision);
        Assert.Equal(first, (await this.Client.GetFromJsonAsync<PackageResponse>(editQuery))!.EditContext!.EditRevision);

        using var edit = await this.Client.PatchAsJsonAsync(path + "?contractVersion=2", new {
            expectedRevision = first,
            metaData = new { title = "Updated content" },
            severity = ulong.MaxValue - 1,
            descriptions = new[] { new { language = "en", text = "Updated description" } },
        });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var geometry = path + "/geometry";
        var editable = (await this.Client.GetFromJsonAsync<PackageGeometryEditResponse>(geometry + "?includeEditContext=true"))!;
        var current = (await this.PackageStateAsync(package.Id)).GeometryRef;
        using var details = await this.Client.PatchAsJsonAsync(geometry, new {
            expectedRevision = editable.GeometryEditContext!.EditRevision,
            detailedGeometry = new { points = new { mode = "replace", geometries = new[] { new { x = 12.5, y = 55.5, spatialReference = new { wkid = 4326 } } } } },
        });
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        Assert.Equal(current, (await this.PackageStateAsync(package.Id)).GeometryRef);
        var member = Assert.Single((await this.ReadPage(membership)).Items).JobStatus;
        Assert.Equal(ToReadStatus(approved), member);
        var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(path + "/history?contractVersion=5"))!;
        Assert.Single(history.Items, item => item.EventType == "jobQcChanged");
        Assert.Single(history.Items, item => item.EventType == "jobStatusChanged");
        Assert.NotNull(Assert.Single(history.Items, item => item.EventType == "descriptionsUpdated").DescriptionChange);
        Assert.NotNull(Assert.Single(history.Items, item => item.EventType == "geometryReplaced").GeometryChange);
        Assert.Contains(history.Items, item => item.EventType == "severityUpdated" && item.Severity == "18446744073709551614");
    }

    [Fact]
    public async Task Geometry_loss_and_rematch_preserve_status_until_an_actual_rebind() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        var binding = await this.Bind(package.Id, pipeline.Id);
        var membership = Members(pipeline.Id, workspace.Id);
        var path = Status(membership, package.Id);
        await this.WaitForCount(membership, 1);
        var done = await this.Write(path, "done", Assert.Single((await this.ReadPage(membership)).Items).JobStatus.Revision);
        var qcPath = $"{membership}/{package.Id}/qc";
        var approved = await this.Review(qcPath, "approve", done.Revision);
        var geometry = $"/v1/packages/{package.Id}/geometry";
        var dispatcher = this.Runtime.Dispatcher;
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var blocking = dispatcher.ExecuteAsync(() => {
            queued.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) { throw new TimeoutException("Test dispatcher barrier was not released."); }
            return true;
        });
        var services = this.App.Services;
        var editor = services.GetRequiredService<PackageGeometryService>();
        var status = services.GetRequiredService<WorkspaceService>();
        Task<PackageState?>? move = null;
        Task<JobStatusMutationResponse>? pending = null;
        Task<JobStatusMutationResponse>? pendingQc = null;
        try {
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // The real geometry writer owns EditGate while its native update is queued.
            move = editor.ReplaceAsync(package.Id, new AddPackageGeometryRequest {
                Aoi = DistantGeometry, Points = DistantDetailPoints,
            }, default, Actor);
            pending = status.SetJobStatusAsync(pipeline.Id, workspace.Id, package.Id,
                new("open", approved.Revision), Actor, default);
            pendingQc = status.SetJobQcAsync(pipeline.Id, workspace.Id, package.Id,
                new("undoApproval", approved.Revision, null), Actor, default);
            Assert.False(pending.IsCompleted);
            Assert.False(pendingQc.IsCompleted);
        }
        finally { release.Set(); }
        await blocking.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(await move!.WaitAsync(TimeSpan.FromSeconds(10)));
        var lost = await Assert.ThrowsAsync<JobStatusConflictException>(() => pending!.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("jobMembershipChanged", lost.Reason);
        Assert.Equal("jobMembershipChanged", (await Assert.ThrowsAsync<JobStatusConflictException>(() =>
            pendingQc!.WaitAsync(TimeSpan.FromSeconds(10)))).Reason);
        await this.WaitForCount(membership, 0);
        Assert.Empty((await this.ReadPage(membership + "?includeAoi=false")).Items);
        await this.ExpectConflict(path, "open", done.Revision, "jobMembershipChanged");

        using var back = await this.Client.PutAsJsonAsync(geometry, new { aoi = Geometry, points = OriginalDetailPoints });
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        await this.WaitForCount(membership, 1);
        var rematched = Assert.Single((await this.ReadPage(membership)).Items).JobStatus;
        Assert.Equal(ToReadStatus(approved), rematched);
        Assert.Equal(rematched, Assert.Single((await this.ReadPage(membership + "?includeAoi=false")).Items).JobStatus);

        var decision = $"/v1/packages/{package.Id}/discarded";
        using var blockedDiscard = await this.Client.PutAsJsonAsync(decision, new { operationId = Guid.NewGuid(), discarded = true, reason = "Still assigned" });
        Assert.Equal(HttpStatusCode.Conflict, blockedDiscard.StatusCode);
        using var unbound = await this.Client.DeleteAsync($"/v1/dispatcher/bindings/{Uri.EscapeDataString(binding.Id!)}");
        Assert.Equal(HttpStatusCode.NoContent, unbound.StatusCode);
        using var discarded = await this.Client.PutAsJsonAsync(decision, new { operationId = Guid.NewGuid(), discarded = true, reason = "Unassigned" });
        Assert.Equal(HttpStatusCode.OK, discarded.StatusCode);
        await this.ExpectConflict(path, "open", done.Revision, "jobMembershipChanged");
        using var reopened = await this.Client.PutAsJsonAsync(decision, new { operationId = Guid.NewGuid(), discarded = false });
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        await this.ExpectConflict(path, "open", done.Revision, "jobMembershipChanged");
        await this.Bind(package.Id, pipeline.Id);
        await this.WaitForCount(membership, 1);
        var current = Assert.Single((await this.ReadPage(membership)).Items).JobStatus;
        Assert.Equal(current, Assert.Single((await this.ReadPage(membership + "?includeAoi=false")).Items).JobStatus);
        Assert.Equal("open", current.Status);
        Assert.Equal("notReady", current.Qc.Status);
        Assert.Null(current.CompilationEventId);
        Assert.Null(current.UpdatedBy);
        await this.ExpectConflict(path, "open", done.Revision, "jobStatusRevisionConflict");
        await this.ExpectQcConflict(qcPath, "approve", approved.Revision, "jobStatusRevisionConflict");
        var timeline = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>($"/v1/packages/{package.Id}/history?contractVersion=5"))!;
        Assert.Single(timeline.Items, item => item.EventType == "jobStatusChanged");
        Assert.Single(timeline.Items, item => item.EventType == "jobQcChanged");
    }

    [Fact]
    public async Task Cancellation_while_waiting_for_assignment_releases_geometry_gate_and_allows_next_write() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        await this.Bind(package.Id, pipeline.Id);
        var membership = Members(pipeline.Id, workspace.Id);
        await this.WaitForCount(membership, 1);
        var revision = Assert.Single((await this.ReadPage(membership)).Items).JobStatus.Revision;
        var status = this.App.Services.GetRequiredService<WorkspaceService>();
        using var token = new CancellationTokenSource();
        var assignment = PipelineAssignmentService.MutationGate;
        await assignment.WaitAsync();
        try {
            var pending = status.SetJobStatusAsync(pipeline.Id, workspace.Id, package.Id, new("done", revision), Actor, token.Token);
            var pendingQc = status.SetJobQcAsync(pipeline.Id, workspace.Id, package.Id,
                new("approve", revision, null), Actor, token.Token);
            Assert.False(pending.IsCompleted);
            Assert.False(pendingQc.IsCompleted);
            token.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingQc.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally { assignment.Release(); }
        Assert.True((await this.Write(Status(membership, package.Id), "noUpdate", revision).WaitAsync(TimeSpan.FromSeconds(10))).Changed);
    }

    [Fact]
    public async Task Unbind_waits_for_a_valid_status_append_and_discard_preserves_that_history() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        var binding = await this.Bind(package.Id, pipeline.Id);
        var membership = Members(pipeline.Id, workspace.Id);
        await this.WaitForCount(membership, 1);
        var revision = Assert.Single((await this.ReadPage(membership)).Items).JobStatus.Revision;
        var job = this.App.Services.GetRequiredService<WorkspaceService>();
        var assignments = this.App.Services.GetRequiredService<PipelineAssignmentService>();

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var barrier = this.Runtime.Dispatcher.ExecuteAsync(() => {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(25))) { throw new TimeoutException("Test dispatcher barrier was not released."); }
            return true;
        });
        Task<JobStatusMutationResponse>? status = null;
        Task? unbind = null;
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            status = job.SetJobStatusAsync(pipeline.Id, workspace.Id, package.Id, new("done", revision), Actor, default);
            await this.App.EventuallyAsync(() => Task.FromResult(PipelineAssignmentService.MutationGate.CurrentCount == 0));
            unbind = assignments.RemoveAsync(binding.Id!, default, Actor);
            Assert.False(unbind.IsCompleted);
            Assert.False(status.IsCompleted);
        }
        finally { release.Set(); }

        await barrier.WaitAsync(TimeSpan.FromSeconds(10));
        var committed = await status!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(committed.Changed);
        await unbind!.WaitAsync(TimeSpan.FromSeconds(10));
        using var discarded = await this.Client.PutAsJsonAsync($"/v1/packages/{package.Id}/discarded",
            new { operationId = Guid.NewGuid(), discarded = true, reason = "Unassigned" });
        Assert.Equal(HttpStatusCode.OK, discarded.StatusCode);
        await this.ExpectConflict(Status(membership, package.Id), "open", committed.Revision, "jobMembershipChanged");
        var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(
            $"/v1/packages/{package.Id}/history?contractVersion=4"))!;
        var recorded = Assert.Single(history.Items, item => item.EventType == "jobStatusChanged");
        Assert.Equal(committed.UpdatedAtUtc, recorded.OccurredAtUtc);
        Assert.Single(history.Items, item => item.EventType == "pipelineUnassigned");
        Assert.Single(history.Items, item => item.EventType == "packageDiscarded");
    }

    [Fact]
    public async Task Missing_round_evidence_is_an_unavailable_page_and_missing_native_coverage_is_a_server_error() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        var binding = await this.Bind(package.Id, pipeline.Id);
        var membership = Members(pipeline.Id, workspace.Id);
        await this.WaitForCount(membership, 1);
        var revision = Assert.Single((await this.ReadPage(membership)).Items).JobStatus.Revision;
        var repository = this.App.Services.GetRequiredService<DispatchRepository>();
        var other = await this.WorkspaceAsync(pipeline.Id, Geometry, "Other");
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            repository.DeleteWorkspaceGeometry($"surface::{other.Id}");
            return true;
        });
        using var broken = await this.Client.PutAsJsonAsync(Status(Members(pipeline.Id, other.Id), package.Id),
            new { status = "done", expectedRevision = revision });
        Assert.Equal(HttpStatusCode.InternalServerError, broken.StatusCode);
        Assert.DoesNotContain("GlobalID", await broken.Content.ReadAsStringAsync());
        using var brokenQc = await this.Client.PostAsJsonAsync($"{Members(pipeline.Id, other.Id)}/{package.Id}/qc",
            new { action = "reject", expectedRevision = revision, reason = "Private QC text" });
        Assert.Equal(HttpStatusCode.InternalServerError, brokenQc.StatusCode);
        Assert.DoesNotContain("Private QC text", await brokenQc.Content.ReadAsStringAsync());

        var store = this.App.Services.GetRequiredService<InMemoryEventStore>();
        var streams = this.App.Services.GetRequiredService<StreamNameMap>();
        // Remove retained stream evidence while leaving the separate membership index stale.
        await store.DeleteStream(streams.GetStreamName(new BindingId(binding.Id!)), ExpectedStreamVersion.Any, default);
        using var direct = await this.Client.GetAsync(membership);
        Assert.Equal(HttpStatusCode.InternalServerError, direct.StatusCode);
        using var unprovableQc = await this.Client.PostAsJsonAsync($"{membership}/{package.Id}/qc",
            new { action = "approve", expectedRevision = revision });
        Assert.Equal(HttpStatusCode.InternalServerError, unprovableQc.StatusCode);
        var overview = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/overview"))!;
        Assert.Null(overview.Items.Single(item => item.Workspace.Id == workspace.Id).Packages);
        using var reduced = await this.Client.GetAsync(membership + "?includeAoi=false");
        Assert.Equal(HttpStatusCode.InternalServerError, reduced.StatusCode);
        var unavailable = await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(
            $"/v1/pipelines/{pipeline.Id}/workspaces/overview?includeAoi=false");
        Assert.All(unavailable!.Items, item => Assert.Null(item.Packages));
    }

    [Fact]
    public async Task Qc_receipts_and_history_agree_across_current_member_reads() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        await this.Bind(package.Id, pipeline.Id);
        var members = Members(pipeline.Id, workspace.Id);
        await this.WaitForCount(members, 1);
        var qcPath = $"{members}/{package.Id}/qc";
        var statusPath = Status(members, package.Id);
        var initial = Assert.Single((await this.ReadPage(members)).Items).JobStatus;
        Assert.Equal(new JobQcResponse("notReady", null, null, null), initial.Qc);
        await this.ExpectQcConflict(qcPath, "approve", initial.Revision, "jobQcTransitionConflict");

        this.User(@"PROD\B100001");
        using var claim = await this.Client.PostAsJsonAsync($"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock", new { expectedOwner = (string?)null });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        this.User(Actor);
        var completed = await this.Write(statusPath, "noUpdate", initial.Revision);
        this.User(@"PROD\B100003");
        var approved = await this.Review(qcPath, "approve", completed.Revision);
        Assert.True(approved.Changed);
        Assert.Equal("noUpdate", approved.Status);
        Assert.Equal("approved", approved.Qc.Status);
        Assert.Equal(@"PROD\B100003", approved.Qc.UpdatedBy);
        Assert.Equal(Actor, approved.UpdatedBy);
        Assert.Equal(completed.CompilationEventId, approved.CompilationEventId);
        Assert.Equal(completed.UpdatedAtUtc, approved.UpdatedAtUtc);
        Assert.Equal(approved with { Changed = false }, await this.Review(qcPath, "approve", approved.Revision));
        await this.ExpectConflict(statusPath, "noUpdate", completed.Revision, "jobStatusRevisionConflict");
        await this.ExpectQcConflict(qcPath, "reject", approved.Revision, "jobQcTransitionConflict", "Correction");

        var undone = await this.Review(qcPath, "undoApproval", approved.Revision);
        Assert.Equal("pending", undone.Qc.Status);
        Assert.Equal(completed.CompilationEventId, undone.CompilationEventId);
        const string reason = "Ret geometri.\nPrøv igen.";
        var rejected = await this.Review(qcPath, "reject", undone.Revision, $"  {reason}  ");
        Assert.Equal("open", rejected.Status);
        Assert.Equal("notReady", rejected.Qc.Status);
        Assert.Equal(reason, rejected.Qc.Rejection!.Reason);
        Assert.Equal(rejected.UpdatedAtUtc, rejected.Qc.UpdatedAtUtc);
        Assert.Equal(@"PROD\B100003", rejected.UpdatedBy);
        Assert.Equal(rejected.UpdatedBy, rejected.Qc.Rejection.Actor);
        await this.ExpectQcConflict(qcPath, "reject", undone.Revision, "jobStatusRevisionConflict", reason);
        Assert.Equal(rejected.Qc.Rejection.EventId, rejected.CompilationEventId);
        var expected = ToReadStatus(rejected);
        var pageMember = Assert.Single((await this.ReadPage(members + "?pageSize=1")).Items);
        var overview = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/overview"))!;
        var overviewWorkspace = Assert.Single(overview.Items, item => item.Workspace.Id == workspace.Id);
        var overviewMember = Assert.Single(overviewWorkspace.Packages!.Items);
        var mcp = new CatalogueReadTools(this.App.Services.GetRequiredService<IDataCatalogueReadService>(),
            new HttpContextAccessor(), NullLogger<CatalogueReadTools>.Instance);
        var toolMember = Assert.Single((await mcp.ListWorkspacePackages(pipeline.Id, workspace.Id, default, pageSize: 1)).Items);
        Assert.Equal(package.Id, pageMember.PackageId);
        Assert.Equal((pageMember.PackageId, pageMember.ShortId), (overviewMember.PackageId, overviewMember.ShortId));
        Assert.Equal((pageMember.PackageId, pageMember.ShortId), (toolMember.PackageId, toolMember.ShortId));
        Assert.Equal(expected, pageMember.JobStatus);
        Assert.Equal(expected, Assert.Single((await this.ReadPage(members + "?includeAoi=false")).Items).JobStatus);
        var lean = await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(
            $"/v1/pipelines/{pipeline.Id}/workspaces/overview?includeAoi=false");
        Assert.Equal(expected, Assert.Single(lean!.Items.Single(item => item.Workspace.Id == workspace.Id).Packages!.Items).JobStatus);
        Assert.True(JsonElement.DeepEquals(pageMember.Aoi, toolMember.Aoi));
        Assert.Equal(expected, overviewMember.JobStatus);
        Assert.Equal(expected, toolMember.JobStatus);
        Assert.Equal(pageMember.Aoi.GetRawText(), overviewMember.Aoi.GetRawText());
        Assert.Equal(pageMember.Aoi.GetRawText(), toolMember.Aoi.GetRawText());

        var history = $"/v1/packages/{package.Id}/history";
        foreach (var query in new[] { "05", "%205", "5&contractVersion=5", "6" }) {
            using var invalid = await this.Client.GetAsync(history + "?contractVersion=" + query);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        foreach (var version in new[] { 1, 2, 3, 4 }) {
            using var old = await this.Client.GetAsync(history + $"?contractVersion={version}&before={rejected.Qc.Rejection.EventId}");
            Assert.Equal(HttpStatusCode.Conflict, old.StatusCode);
            Assert.Equal("historyContractUpgradeRequired", await Reason(old));
        }
        var timeline = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(history + "?contractVersion=5"))!;
        Assert.Equal(5, timeline.ContractVersion);
        Assert.Equal(3, timeline.Items.Count(item => item.EventType == "jobQcChanged"));
        var completion = Assert.Single(timeline.Items, item => item.EventType == "jobStatusChanged");
        Assert.Equal((completed.CompilationEventId!.Value, completed.UpdatedBy, completed.UpdatedAtUtc!.Value),
            (completion.Id, completion.Actor, completion.OccurredAtUtc));
        var entry = Assert.Single(timeline.Items, item => item.Id == rejected.Qc.Rejection.EventId);
        Assert.Equal("jobQcChanged", entry.EventType);
        Assert.Equal(rejected.Qc.Rejection.Actor, entry.Actor);
        Assert.Equal(rejected.Qc.Rejection.OccurredAtUtc, entry.OccurredAtUtc);
        Assert.Equal(workspace.DisplayName, entry.JobQcChange!.WorkspaceName);
        Assert.Equal(pipeline.DisplayName, entry.PipelineName);
        Assert.Equal(reason, entry.JobQcChange.Reason);

        this.User(Actor);
        var recompiled = await this.Write(statusPath, "done", rejected.Revision);
        Assert.Null(recompiled.Qc.Rejection);
        var reapproved = await this.Review(qcPath, "approve", recompiled.Revision);
        var reopened = await this.Write(statusPath, "open", reapproved.Revision);
        Assert.Equal(new JobQcResponse("notReady", null, null, null), reopened.Qc);
        var refreshed = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(history + "?contractVersion=5"))!;
        var invalidation = Assert.Single(refreshed.Items, item => item.JobQcChange?.Action == "compilationChanged");
        Assert.Equal(invalidation.Id, reopened.CompilationEventId);
        Assert.Equal(reopened.UpdatedBy, invalidation.Actor);
        Assert.Equal(reopened.UpdatedAtUtc, invalidation.OccurredAtUtc);
        Assert.Equal(("done", "open", "approved", "notReady"), (invalidation.JobQcChange!.CompilationBefore,
            invalidation.JobQcChange.CompilationAfter, invalidation.JobQcChange.QcBefore, invalidation.JobQcChange.QcAfter));
        Assert.Contains(refreshed.Items, item => item.Id == entry.Id && item.JobQcChange?.Reason == reason);
    }

    [Fact]
    public async Task Qc_rejects_bad_requests_before_membership_and_does_not_change_the_current_revision() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        var members = Members(pipeline.Id, workspace.Id);
        var path = $"{members}/{package.Id}/qc";
        var shapedToken = new string('A', 64);
        await this.ExpectQcConflict(path, "approve", shapedToken, "jobMembershipChanged");
        await this.Bind(package.Id, pipeline.Id);
        await this.WaitForCount(members, 1);
        var initial = Assert.Single((await this.ReadPage(members)).Items).JobStatus;
        var completed = await this.Write(Status(members, package.Id), "done", initial.Revision);
        object[] invalid = [
            new { action = "Approve", expectedRevision = completed.Revision },
            new { action = "compilationChanged", expectedRevision = completed.Revision },
            new { action = "approve", expectedRevision = new string('a', 64) },
            new { action = "approve", expectedRevision = completed.Revision, reason = "" },
            new { action = "undoApproval", expectedRevision = completed.Revision, reason = "Extra" },
            new { action = "reject", expectedRevision = completed.Revision },
            new { action = "reject", expectedRevision = shapedToken, reason = " \n " },
            new { action = "reject", expectedRevision = completed.Revision, reason = new string(' ', 4000) + "x" },
            new { action = "reject", expectedRevision = completed.Revision, reason = new string('x', 4001) },
            new { action = "approve", expectedRevision = completed.Revision, actor = "spoofed" },
            new { action = "approve", expectedRevision = completed.Revision, occurredAtUtc = DateTimeOffset.UtcNow },
            new { action = "reject", expectedRevision = completed.Revision, reason = 12 },
        ];
        foreach (var body in invalid) {
            using var response = await this.Client.PostAsJsonAsync(path, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        var valid = new { action = "approve", expectedRevision = completed.Revision };
        using var missing = await this.Client.PostAsJsonAsync($"{members}/unknown/qc", valid);
        using var malformed = await this.Client.PostAsJsonAsync($"{Members(pipeline.Id, "wrong")}/{package.Id}/qc", valid);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);

        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var forbidden = await this.Client.PostAsJsonAsync(path, valid);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        this.Client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var unauthorized = await this.Client.PostAsJsonAsync(path, valid);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        this.User(Actor);

        Assert.Equal(completed.Revision, Assert.Single((await this.ReadPage(members)).Items).JobStatus.Revision);
        var maximum = string.Concat(Enumerable.Repeat("😀", 2000));
        Assert.Equal(4000, maximum.Length);
        Assert.Equal(maximum, (await this.Review(path, "reject", completed.Revision, maximum)).Qc.Rejection!.Reason);
    }

    private async Task<JobStatusMutationResponse> Review(string path, string action, string expectedRevision, string? reason = null) {
        using var response = await this.Client.PostAsJsonAsync(path, new { action, expectedRevision, reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        return await ReadReceipt(response);
    }

    private async Task ExpectQcConflict(string path, string action, string revision, string conflict, string? reason = null) {
        using var response = await this.Client.PostAsJsonAsync(path, new { action, expectedRevision = revision, reason });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        Assert.Equal(conflict, await Reason(response));
    }

    private Task<BindingResponse> Bind(string packageId, string pipelineId) =>
        this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId, pipelineId });

    private static string Members(string pipelineId, string workspaceId) => $"/v1/pipelines/{pipelineId}/workspaces/{workspaceId}/packages";

    private static string Status(string members, string packageId) => $"{members}/{packageId}/status";

    private async Task<PagedResponse<WorkspacePackageResponse>> ReadPage(string path) =>
        (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path))!;

    private Task WaitForCount(string path, int count) =>
        this.App.EventuallyAsync(async () => (await this.ReadPage(path)).TotalCount == count);

    private async Task<JobStatusMutationResponse> Write(string path, string status, string expectedRevision) {
        using var response = await this.Client.PutAsJsonAsync(path, new { status, expectedRevision });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        return await ReadReceipt(response);
    }

    private static async Task<JobStatusMutationResponse> ReadReceipt(HttpResponseMessage response) {
        using var wire = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var id = wire.RootElement.GetProperty("compilationEventId");
        var receipt = wire.RootElement.Deserialize<JobStatusMutationResponse>(JsonSerializerOptions.Web)!;
        Assert.Equal(id.ValueKind == JsonValueKind.Null ? (Guid?)null : id.GetGuid(), receipt.CompilationEventId);
        return receipt;
    }

    private static JobStatusResponse ToReadStatus(JobStatusMutationResponse receipt) =>
        new(receipt.Status, receipt.Revision, receipt.UpdatedAtUtc, receipt.UpdatedBy, receipt.Qc) {
            CompilationEventId = receipt.CompilationEventId,
        };

    private async Task ExpectConflict(string path, string status, string expectedRevision, string reason) {
        using var response = await this.Client.PutAsJsonAsync(path, new { status, expectedRevision });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(reason, await Reason(response));
    }

    private static async Task<string?> Reason(HttpResponseMessage response) {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("reason").GetString();
    }
}
