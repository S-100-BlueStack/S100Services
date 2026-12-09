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
        var row = Assert.Single(firstPage.Items);
        Assert.NotEqual(row.PackageId, Assert.Single(secondPage.Items).PackageId);
        using var wire = JsonDocument.Parse(await this.Client.GetStringAsync(members + "?pageSize=1"));
        var initial = wire.RootElement.GetProperty("items")[0].GetProperty("jobStatus");
        Assert.Equal("open", initial.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("updatedAtUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("updatedBy").ValueKind);
        Assert.False(string.IsNullOrEmpty(row.JobStatus.Revision));
        var siblingBefore = (await this.ReadPage(Members(pipeline.Id, sibling.Id))).Items.Single(item => item.PackageId == row.PackageId).JobStatus;
        Assert.NotEqual(row.JobStatus.Revision, siblingBefore.Revision);

        this.User(@"PROD\B100001");
        using var claim = await this.Client.PostAsJsonAsync($"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock", new { expectedOwner = (string?)null });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        this.User(Actor);
        var path = Status(members, row.PackageId);
        var written = await this.Write(path, "done", row.JobStatus.Revision);
        Assert.True(written.Changed);
        Assert.Equal(Actor, written.UpdatedBy);
        Assert.NotNull(written.UpdatedAtUtc);
        Assert.Equal(written with { Changed = false }, await this.Write(path, "done", written.Revision));
        await this.ExpectConflict(path, "done", row.JobStatus.Revision, "jobStatusRevisionConflict");
        Assert.Equal(siblingBefore, (await this.ReadPage(Members(pipeline.Id, sibling.Id))).Items.Single(item => item.PackageId == row.PackageId).JobStatus);

        var latest = Assert.Single((await this.ReadPage(members + "?pageSize=1")).Items);
        Assert.Equal(new JobStatusResponse(written.Status, written.Revision, written.UpdatedAtUtc, written.UpdatedBy), latest.JobStatus);
        var overview = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/overview"))!;
        var overviewMember = overview.Items.Single(item => item.Workspace.Id == workspace.Id).Packages!.Items.Single(item => item.PackageId == row.PackageId);
        var mcp = new CatalogueReadTools(this.App.Services.GetRequiredService<IDataCatalogueReadService>(),
            new HttpContextAccessor(), NullLogger<CatalogueReadTools>.Instance);
        var toolMember = Assert.Single((await mcp.ListWorkspacePackages(pipeline.Id, workspace.Id, default, pageSize: 1)).Items);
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
    public async Task Editor_changes_preserve_status_and_history_v4_retains_all_editor_evidence() {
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
        Assert.Equal(status.Revision, Assert.Single((await this.ReadPage(membership)).Items).JobStatus.Revision);
        var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(path + "/history?contractVersion=4"))!;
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
        try {
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // The real geometry writer owns EditGate while its native update is queued.
            move = editor.ReplaceAsync(package.Id, new AddPackageGeometryRequest {
                Aoi = DistantGeometry, Points = DistantDetailPoints,
            }, default, Actor);
            pending = status.SetJobStatusAsync(pipeline.Id, workspace.Id, package.Id,
                new("open", done.Revision), Actor, default);
            Assert.False(pending.IsCompleted);
        }
        finally { release.Set(); }
        await blocking.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(await move!.WaitAsync(TimeSpan.FromSeconds(10)));
        var lost = await Assert.ThrowsAsync<JobStatusConflictException>(() => pending!.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("jobMembershipChanged", lost.Reason);
        await this.WaitForCount(membership, 0);
        await this.ExpectConflict(path, "open", done.Revision, "jobMembershipChanged");

        using var back = await this.Client.PutAsJsonAsync(geometry, new { aoi = Geometry, points = OriginalDetailPoints });
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        await this.WaitForCount(membership, 1);
        Assert.Equal(done.Revision, Assert.Single((await this.ReadPage(membership)).Items).JobStatus.Revision);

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
        Assert.Equal("open", current.Status);
        Assert.Null(current.UpdatedBy);
        await this.ExpectConflict(path, "open", done.Revision, "jobStatusRevisionConflict");
        var timeline = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>($"/v1/packages/{package.Id}/history?contractVersion=4"))!;
        Assert.Single(timeline.Items, item => item.EventType == "jobStatusChanged");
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
            Assert.False(pending.IsCompleted);
            token.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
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

        var store = this.App.Services.GetRequiredService<InMemoryEventStore>();
        var streams = this.App.Services.GetRequiredService<StreamNameMap>();
        // Remove retained stream evidence while leaving the separate membership index stale.
        await store.DeleteStream(streams.GetStreamName(new BindingId(binding.Id!)), ExpectedStreamVersion.Any, default);
        using var direct = await this.Client.GetAsync(membership);
        Assert.Equal(HttpStatusCode.InternalServerError, direct.StatusCode);
        var overview = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/overview"))!;
        Assert.Null(overview.Items.Single(item => item.Workspace.Id == workspace.Id).Packages);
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
        return (await response.Content.ReadFromJsonAsync<JobStatusMutationResponse>())!;
    }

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
