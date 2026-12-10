using System.Net;
using System.Net.Http.Json;
using DataCatalague.Api.Mcp;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ActorProfileEndpointTests(CatalogueFixture runtime)
{
    private sealed class DirectoryStub : IActorProfileDirectory
    {
        private int _calls;
        public int Calls => Volatile.Read(ref this._calls);
        public ActorProfileResponse? Find(string actor) {
            Interlocked.Increment(ref this._calls);
            return actor == @"PROD\unavailable" ? null : new ActorProfileResponse(actor, "Example user", null, null);
        }
    }

    [Fact]
    public async Task Profile_read_requires_access_and_resolves_only_an_event_in_the_selected_package() {
        var directory = new DirectoryStub();
        await using var app = await CatalogueApplication.CreateAsync(runtime, configureServices: services => {
            services.RemoveAll<IActorProfileDirectory>();
            services.AddSingleton<IActorProfileDirectory>(directory);
        });
        var client = app.Client;
        await app.CreateAsync<CategoryResponse>("/v1/dispatcher/categories", new { id = "test", displayName = "Test", description = "Test fixtures", prefix = "TT" });
        const string actor = @"PROD\B123456";
        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, actor);
        var package = await app.CreateAsync<PackageResponse>("/v1/packages", new { category = "test", absoluteUri = "https://example.org/input.zip", esriJSON = CatalogueTest.Geometry });
        var other = await app.CreateAsync<PackageResponse>("/v1/packages", new { category = "test", absoluteUri = "https://example.org/other.zip", esriJSON = CatalogueTest.DistantGeometry });
        var history = (await client.GetFromJsonAsync<PackageHistoryResponse>($"/v1/packages/{package.Id}/history"))!;
        var created = Assert.Single(history.Items, item => item.EventType == "packageCreated");
        var severity = Assert.Single(history.Items, item => item.EventType == "severityUpdated");
        var path = $"/v1/packages/{package.Id}/history/{created.Id}/profile";

        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, @"PROD\reader");
        client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/packages/{other.Id}/history/{created.Id}/profile")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/packages/{package.Id}/history/{Guid.NewGuid()}/profile")).StatusCode);
        Assert.Equal(0, directory.Calls);

        using var response = await client.GetAsync(path + "?actor=spoofed");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        var profile = (await response.Content.ReadFromJsonAsync<ActorProfileResponse>())!;
        Assert.Equal(actor, profile.Actor);
        Assert.Equal("Example user", profile.DisplayName);
        Assert.Equal(actor, (await client.GetFromJsonAsync<ActorProfileResponse>($"/v1/packages/{package.Id}/history/{severity.Id}/profile"))!.Actor);
        Assert.Equal(1, directory.Calls);
    }

    [Fact]
    public async Task Compilation_references_resolve_profiles_directly_without_loading_history() {
        var directory = new DirectoryStub();
        await using var app = await CatalogueApplication.CreateAsync(runtime, configureServices: services => {
            services.RemoveAll<IActorProfileDirectory>();
            services.AddSingleton<IActorProfileDirectory>(directory);
        });
        var client = app.Client;
        await app.CreateAsync<CategoryResponse>("/v1/dispatcher/categories", new { id = "test", displayName = "Test", description = "Test fixtures", prefix = "TT" });
        var pipeline = await app.CreateAsync<PipelineResponse>("/v1/pipelines", new { displayName = "Pipeline", description = "Test" });
        var withWorkspace = await app.CreateAsync<PipelineResponse>($"/v1/pipelines/{pipeline.Id}/workspaces", new {
            displayName = "Workspace", displayScale = new { maximumDisplayScale = 1, minimumDisplayScale = 20000000 }, esriJSON = CatalogueTest.Geometry,
        });
        var workspace = Assert.Single(withWorkspace.Workspaces);
        var package = await app.CreateAsync<PackageResponse>("/v1/packages", new {
            category = "test", absoluteUri = "https://example.org/input.zip", esriJSON = CatalogueTest.Geometry,
        });
        var other = await app.CreateAsync<PackageResponse>("/v1/packages", new {
            category = "test", absoluteUri = "https://example.org/other.zip", esriJSON = CatalogueTest.DistantGeometry,
        });
        await app.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        var packages = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        var history = $"/v1/packages/{package.Id}/history";
        await app.EventuallyAsync(async () => (await ReadMembers()).TotalCount == 1);

        const string compiler = @"PROD\B123456";
        const string reviewer = @"PROD\B123457";
        UseAccount(compiler);
        var initial = Assert.Single((await ReadMembers()).Items).JobStatus;
        var completed = await Compile("noUpdate", initial.Revision);
        UseAccount(reviewer);
        var approved = await Review("approve", completed.Revision);
        var undone = await Review("undoApproval", approved.Revision);
        Assert.Equal(completed.CompilationEventId, approved.CompilationEventId);
        Assert.Equal(completed.CompilationEventId, undone.CompilationEventId);
        Assert.Equal(reviewer, undone.Qc.UpdatedBy);

        var member = Assert.Single((await ReadMembers()).Items);
        var overview = (await client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/overview"))!;
        var overviewMember = Assert.Single(Assert.Single(overview.Items).Packages!.Items);
        var mcp = new CatalogueReadTools(app.Services.GetRequiredService<IDataCatalogueReadService>(),
            new HttpContextAccessor(), NullLogger<CatalogueReadTools>.Instance);
        var toolMember = Assert.Single((await mcp.ListWorkspacePackages(pipeline.Id, workspace.Id, default)).Items);
        Assert.Equal(member.JobStatus, overviewMember.JobStatus);
        Assert.Equal(member.JobStatus, toolMember.JobStatus);
        Assert.Equal(package.Id, member.PackageId);
        Assert.Equal(compiler, member.JobStatus.UpdatedBy);
        Assert.Equal(undone.CompilationEventId, member.JobStatus.CompilationEventId);
        Assert.NotNull(member.JobStatus.CompilationEventId);
        var compilationId = member.JobStatus.CompilationEventId.Value;
        Assert.NotEqual(Guid.Empty, compilationId);
        Assert.Equal(0, directory.Calls);

        var profilePath = $"{history}/{compilationId}/profile";
        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var unauthorized = await client.GetAsync(profilePath);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        UseAccount(@"PROD\reader");
        client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var forbidden = await client.GetAsync(profilePath);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");

        using var wrongPackage = await client.GetAsync($"/v1/packages/{other.Id}/history/{compilationId}/profile");
        Assert.Equal(HttpStatusCode.NotFound, wrongPackage.StatusCode);
        using var unknownEvent = await client.GetAsync($"{history}/{Guid.NewGuid()}/profile");
        Assert.Equal(HttpStatusCode.NotFound, unknownEvent.StatusCode);
        Assert.Equal(0, directory.Calls);
        using var profile = await client.GetAsync(profilePath + "?actor=spoofed");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.True(profile.Headers.CacheControl?.NoStore == true);
        Assert.Equal(compiler, (await profile.Content.ReadFromJsonAsync<ActorProfileResponse>())!.Actor);
        Assert.Equal(1, directory.Calls);

        UseAccount(reviewer);
        var rejected = await Review("reject", undone.Revision, "Verify geometry");
        Assert.Equal(rejected.Qc.Rejection!.EventId, rejected.CompilationEventId);
        UseAccount(compiler);
        var recompiled = await Compile("done", rejected.Revision);
        UseAccount(reviewer);
        var reapproved = await Review("approve", recompiled.Revision);
        UseAccount(compiler);
        var invalidated = await Compile("noUpdate", reapproved.Revision);
        Assert.NotEqual(recompiled.CompilationEventId, invalidated.CompilationEventId);
        Assert.Equal(1, directory.Calls);

        UseAccount(@"PROD\reader");
        Assert.Equal(reviewer, (await client.GetFromJsonAsync<ActorProfileResponse>($"{history}/{rejected.CompilationEventId}/profile"))!.Actor);
        Assert.Equal(compiler, (await client.GetFromJsonAsync<ActorProfileResponse>($"{history}/{invalidated.CompilationEventId}/profile"))!.Actor);
        Assert.Equal(2, directory.Calls);

        UseAccount(@"PROD\unavailable");
        var unavailable = await Compile("done", invalidated.Revision);
        Assert.Equal(2, directory.Calls);
        using var missingProfile = await client.GetAsync($"{history}/{unavailable.CompilationEventId}/profile");
        Assert.Equal(HttpStatusCode.NoContent, missingProfile.StatusCode);
        Assert.Equal(3, directory.Calls);

        var timeline = (await client.GetFromJsonAsync<PackageHistoryResponse>(history + "?contractVersion=5"))!;
        Assert.Equal(5, timeline.ContractVersion);
        AssertHistory(completed, "jobStatusChanged");
        AssertHistory(rejected, "jobQcChanged", "reject");
        AssertHistory(invalidated, "jobQcChanged", "compilationChanged");
        AssertHistory(unavailable, "jobStatusChanged");
        Assert.Equal(3, directory.Calls);

        void UseAccount(string account) {
            client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
            client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, account);
        }

        async Task<PagedResponse<WorkspacePackageResponse>> ReadMembers() =>
            (await client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(packages))!;

        async Task<JobStatusMutationResponse> Compile(string status, string expectedRevision) {
            using var response = await client.PutAsJsonAsync($"{packages}/{package.Id}/status", new { status, expectedRevision });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JobStatusMutationResponse>())!;
        }

        async Task<JobStatusMutationResponse> Review(string action, string expectedRevision, string? reason = null) {
            using var response = await client.PostAsJsonAsync($"{packages}/{package.Id}/qc", new { action, expectedRevision, reason });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JobStatusMutationResponse>())!;
        }

        void AssertHistory(JobStatusMutationResponse receipt, string eventType, string? action = null) {
            var entry = Assert.Single(timeline.Items, item => item.Id == receipt.CompilationEventId);
            Assert.Equal(eventType, entry.EventType);
            Assert.Equal(action, entry.JobQcChange?.Action);
            Assert.Equal(receipt.UpdatedBy, entry.Actor);
            Assert.Equal(receipt.UpdatedAtUtc, entry.OccurredAtUtc);
        }
    }

    [Fact]
    public async Task Comment_get_links_to_the_exact_profile_event_without_enriching_availability() {
        var directory = new DirectoryStub();
        await using var app = await CatalogueApplication.CreateAsync(runtime, configureServices: services => {
            services.RemoveAll<IActorProfileDirectory>();
            services.AddSingleton<IActorProfileDirectory>(directory);
        });
        var client = app.Client;
        await app.CreateAsync<CategoryResponse>("/v1/dispatcher/categories", new { id = "test", displayName = "Test", description = "Test fixtures", prefix = "TT" });
        const string actor = @"PROD\B123456";
        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, actor);
        var package = await app.CreateAsync<PackageResponse>("/v1/packages", new { category = "test", absoluteUri = "https://example.org/input.zip", esriJSON = CatalogueTest.Geometry });
        var other = await app.CreateAsync<PackageResponse>("/v1/packages", new { category = "test", absoluteUri = "https://example.org/other.zip", esriJSON = CatalogueTest.DistantGeometry });
        var pipeline = await app.CreateAsync<PipelineResponse>("/v1/pipelines", new { displayName = "Test pipeline", description = "Test fixtures" });
        await app.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        var commentsPath = $"/v1/packages/{package.Id}/binding-comments";
        var operationId = Guid.NewGuid();
        using var posted = await client.PostAsJsonAsync(commentsPath, new { operationId, pipelineId = pipeline.Id, text = "Review" });
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        var receipt = await posted.Content.ReadFromJsonAsync<BindingCommentResponse>();
        Assert.NotNull(receipt);
        Assert.Equal(operationId, receipt.Id);

        var comment = Assert.Single((await client.GetFromJsonAsync<BindingCommentPageResponse>($"{commentsPath}?pipelineId={pipeline.Id}"))!.Items);
        Assert.NotNull(comment.HistoryEventId);
        Assert.NotEqual(operationId, comment.HistoryEventId);
        using var batch = await client.PostAsJsonAsync("/v1/packages/binding-comments/availability", new { bindings = new[] { new BindingCommentScope(package.Id, pipeline.Id), new BindingCommentScope(other.Id, pipeline.Id) } });
        Assert.Equal(HttpStatusCode.OK, batch.StatusCode);
        Assert.Equal(0, directory.Calls);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/packages/{other.Id}/history/{comment.HistoryEventId}/profile")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/packages/{package.Id}/history/{operationId}/profile")).StatusCode);
        var profile = await client.GetFromJsonAsync<ActorProfileResponse>($"/v1/packages/{package.Id}/history/{comment.HistoryEventId}/profile");
        Assert.Equal(actor, profile!.Actor);
        Assert.Equal("Example user", profile.DisplayName);
        Assert.Equal(1, directory.Calls);
    }
}
