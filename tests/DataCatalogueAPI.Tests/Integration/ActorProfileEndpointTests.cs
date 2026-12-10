using System.Net;
using System.Net.Http.Json;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
    public async Task Job_workflow_history_resolves_recorded_actors_without_enriching_writes_or_pages() {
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
        await app.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        var packages = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        async Task<PagedResponse<WorkspacePackageResponse>> ReadMembers() =>
            (await client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(packages))!;
        await app.EventuallyAsync(async () => (await ReadMembers()).TotalCount == 1);

        const string actor = @"PROD\B123456";
        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, actor);
        using var write = await client.PutAsJsonAsync($"{packages}/{package.Id}/status", new {
            status = "noUpdate", expectedRevision = Assert.Single((await ReadMembers()).Items).JobStatus.Revision,
        });
        Assert.Equal(HttpStatusCode.OK, write.StatusCode);

        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, @"PROD\reader");
        var history = $"/v1/packages/{package.Id}/history";
        var entry = Assert.Single((await client.GetFromJsonAsync<PackageHistoryResponse>(history + "?contractVersion=4"))!.Items,
            item => item.EventType == "jobStatusChanged");
        Assert.Equal(actor, entry.Actor);
        Assert.Equal(0, directory.Calls);
        var profile = await client.GetFromJsonAsync<ActorProfileResponse>($"{history}/{entry.Id}/profile?actor=spoofed");
        Assert.Equal(actor, profile!.Actor);
        Assert.Equal(1, directory.Calls);

        const string reviewer = @"PROD\unavailable";
        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, reviewer);
        var current = (await write.Content.ReadFromJsonAsync<JobStatusMutationResponse>())!;
        using var rejected = await client.PostAsJsonAsync($"{packages}/{package.Id}/qc", new {
            action = "reject", expectedRevision = current.Revision, reason = "Verify geometry",
        });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var timeline = (await client.GetFromJsonAsync<PackageHistoryResponse>(history + "?contractVersion=5"))!;
        var decision = Assert.Single(timeline.Items, item => item.EventType == "jobQcChanged");
        Assert.Equal(reviewer, decision.Actor);
        Assert.Equal(1, directory.Calls);
        using var unavailable = await client.GetAsync($"{history}/{decision.Id}/profile");
        Assert.Equal(HttpStatusCode.NoContent, unavailable.StatusCode);
        Assert.Equal(2, directory.Calls);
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
