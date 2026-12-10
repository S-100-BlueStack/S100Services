using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class WorkspaceLockProfileTests(CatalogueFixture runtime)
{
    private sealed class DirectoryStub : IActorProfileDirectory
    {
        public ConcurrentQueue<string> Accounts { get; } = new();

        public ActorProfileResponse? Find(string actor) {
            this.Accounts.Enqueue(actor);
            return actor == @"PROD\b100001"
                ? ActiveDirectoryActorProfileDirectory.CreateProfile(actor, "Example account", Encoding.UTF8.GetBytes("<svg/>"))
                : null;
        }
    }

    [Fact]
    public async Task Workspace_lock_profile_resolves_only_the_stored_owner_and_has_b_number_fallback() {
        var directory = new DirectoryStub();
        await using var app = await CatalogueApplication.CreateAsync(runtime, configureServices: services => {
            services.RemoveAll<IActorProfileDirectory>();
            services.AddSingleton<IActorProfileDirectory>(directory);
        });
        var pipeline = await app.CreateAsync<PipelineResponse>("/v1/pipelines", new { displayName = "Test pipeline", description = "Test fixtures" });
        var other = await app.CreateAsync<PipelineResponse>("/v1/pipelines", new { displayName = "Other pipeline", description = "Test fixtures" });
        var created = await app.CreateAsync<PipelineResponse>($"/v1/pipelines/{pipeline.Id}/workspaces", new {
            displayName = "Area", displayScale = new { maximumDisplayScale = 1, minimumDisplayScale = 20000000 }, esriJSON = CatalogueTest.Geometry,
        });
        var workspace = Assert.Single(created.Workspaces);
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock";
        var profilePath = path + "/profile";
        app.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await app.Client.GetAsync(profilePath);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        app.Client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, @"PROD\B100001");
        using var unlocked = await app.Client.GetAsync(profilePath);
        Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        using var claimed = await app.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        Assert.Equal("b100001", (await app.Client.GetFromJsonAsync<WorkspaceLockResponse>(path))!.Owner);
        app.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var disallowed = await app.Client.GetAsync(profilePath);
        Assert.Equal(HttpStatusCode.Forbidden, disallowed.StatusCode);
        app.Client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");
        using var wrongPipeline = await app.Client.GetAsync($"/v1/pipelines/{other.Id}/workspaces/{workspace.Id}/lock/profile");
        Assert.Equal(HttpStatusCode.NotFound, wrongPipeline.StatusCode);
        Assert.Empty(directory.Accounts);

        using var enriched = await app.Client.GetAsync(profilePath + "?actor=arbitrary");
        Assert.Equal(HttpStatusCode.OK, enriched.StatusCode);
        Assert.True(enriched.Headers.CacheControl?.NoStore == true);
        var profile = (await enriched.Content.ReadFromJsonAsync<ActorProfileResponse>())!;
        Assert.Equal(new ActorProfileResponse("b100001", "Example account", null, null), profile);
        Assert.Equal(profile, await app.Client.GetFromJsonAsync<ActorProfileResponse>(profilePath));
        Assert.Equal(@"PROD\b100001", Assert.Single(directory.Accounts));

        app.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        app.Client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, @"PROD\B100002");
        using var takeover = await app.Client.PostAsJsonAsync(path, new { expectedOwner = "b100001" });
        Assert.Equal(HttpStatusCode.OK, takeover.StatusCode);
        using var missing = await app.Client.GetAsync(profilePath);
        Assert.Equal(HttpStatusCode.NoContent, missing.StatusCode);
        Assert.True(missing.Headers.CacheControl?.NoStore == true);
        Assert.Equal("b100002", (await app.Client.GetFromJsonAsync<WorkspaceLockResponse>(path))!.Owner);
        Assert.Equal(new[] { @"PROD\b100001", @"PROD\b100002" }, directory.Accounts);
    }
}
