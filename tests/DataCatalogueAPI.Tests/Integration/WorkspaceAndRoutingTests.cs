using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using ArcGIS.Core.Data;
using DataCatalague.Api.Configuration;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Repositories;
using Eventuous;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalogue.Api.Tests.Infrastructure;
using DataCatalague.Api.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class WorkspaceAndRoutingTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    [Fact]
    public async Task Iis_sub_application_uses_its_path_base_exactly_once() {
        await using var mounted = await CatalogueApplication.CreateAsync(this.Runtime, "/api");
        using var list = await mounted.Client.GetAsync("/api/v1/pipelines");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var duplicate = await mounted.Client.GetAsync("/api/api/v1/pipelines");
        Assert.Equal(HttpStatusCode.NotFound, duplicate.StatusCode);

        using var created = await mounted.Client.PostAsJsonAsync("/api/v1/pipelines", new {
            displayName = "Mounted pipeline",
            description = "PathBase integration check",
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.Location);
        var pipeline = await created.Content.ReadFromJsonAsync<PipelineResponse>();
        Assert.NotNull(pipeline);
        Assert.Equal($"/api/v1/pipelines/{pipeline.Id}", created.Headers.Location!.AbsolutePath);
        using var followed = await mounted.Client.GetAsync(created.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, followed.StatusCode);
        Assert.DoesNotContain("/api/api/v1/", created.Headers.Location.ToString());

        using var openApi = JsonDocument.Parse(await mounted.Client.GetStringAsync("/api/openapi/v1.json"));
        var paths = openApi.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/v1/pipelines", out _));
        Assert.False(paths.TryGetProperty("/api/v1/pipelines", out _));
        var routes = paths.EnumerateObject().Where(path => path.Value.TryGetProperty("get", out var get)
            && get.TryGetProperty("parameters", out var parameters)
            && parameters.EnumerateArray().Any(parameter => parameter.GetProperty("name").GetString() == "includeAoi")).ToArray();
        Assert.Equal(new[] { "/v1/pipelines/{id}/workspaces/overview", "/v1/pipelines/{id}/workspaces/{workspace}/packages" },
            routes.Select(route => route.Name).Order(StringComparer.Ordinal));
        foreach (var route in routes) {
            var parameter = route.Value.GetProperty("get").GetProperty("parameters").EnumerateArray()
                .Single(item => item.GetProperty("name").GetString() == "includeAoi");
            Assert.Equal("query", parameter.GetProperty("in").GetString());
            Assert.False(parameter.TryGetProperty("required", out var required) && required.GetBoolean());
            Assert.Equal("boolean", parameter.GetProperty("schema").GetProperty("type").GetString());
        }
        var schema = openApi.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("WorkspacePackageResponse");
        Assert.True(schema.GetProperty("properties").TryGetProperty("aoi", out _));
        if (schema.TryGetProperty("required", out var fields)) {
            Assert.DoesNotContain("aoi", fields.EnumerateArray().Select(field => field.GetString()));
        }
        using var openApiV2 = JsonDocument.Parse(await mounted.Client.GetStringAsync("/api/openapi/v2.json"));
        // Check the document under PathBase without assuming optional sample endpoints are compiled.
        foreach (var path in openApiV2.RootElement.GetProperty("paths").EnumerateObject()) {
            Assert.False(path.Name.StartsWith("/api/", StringComparison.OrdinalIgnoreCase),
                $"OpenAPI v2 path includes the IIS application prefix: {path.Name}");
        }
    }

    [Theory]
    [InlineData("/v1/pipelines/missing/workspaces/overview")]
    [InlineData("/v1/pipelines/missing/workspaces/00000000-0000-0000-0000-000000000001/packages")]
    public async Task Membership_option_preserves_validation_and_access(string path) {
        Assert.Equal(HttpStatusCode.BadRequest, (await this.Client.GetAsync(path + "?includeAoi=invalid")).StatusCode);
        var lean = path + "?includeAoi=false";
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.GetAsync(lean)).StatusCode);
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        Assert.Equal(HttpStatusCode.Unauthorized, (await this.Client.GetAsync(lean)).StatusCode);
        this.User(@"PROD\outsider");
        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        Assert.Equal(HttpStatusCode.Forbidden, (await this.Client.GetAsync(lean)).StatusCode);
    }

    private async Task CompareMembership(string path, bool overview) {
        async Task<JsonNode> Read(string suffix) {
            using var response = await this.Client.GetAsync(path + suffix);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        }
        var expected = await Read("");
        Assert.True(JsonNode.DeepEquals(expected, await Read("&includeAoi=true")));
        static void Strip(JsonNode page) {
            foreach (var member in page["items"]!.AsArray()) {
                Assert.NotNull(member!["aoi"]!["spatialReference"]);
                Assert.True(member.AsObject().Remove("aoi"));
            }
        }
        if (overview) {
            foreach (var item in expected["items"]!.AsArray()) {
                if (item!["packages"] is { } page) { Strip(page); }
            }
        }
        else { Strip(expected); }
        Assert.True(JsonNode.DeepEquals(expected, await Read("&includeAoi=false")));
    }

    private async Task AssertMixedReads(string pipeline, string workspace, string[] ordered) {
        var reference = $"surface::{workspace}";
        var coverage = this.App.Services.GetRequiredService<DispatchRepository>();
        var repository = this.App.Services.GetRequiredService<PackageRepository>();
        using var batch = new WorkspacePackageReadBatcher(this.Runtime.Dispatcher, coverage, repository);
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch.ReadAsync(pipeline, reference, 1, 1, cancelled, false));

        // Warm both async paths before attempting the six-millisecond coalescing window.
        await batch.ReadGeometryAsync(pipeline, reference, default);
        await batch.ReadAsync(pipeline, reference, 1, 1, default);
        for (var attempt = 0; attempt < 3; attempt++) {
            var full = batch.ReadAsync(pipeline, reference, 1, 1, default);
            var lean = batch.ReadAsync(pipeline, reference, 2, 1, default, false);
            var geometry = batch.ReadGeometryAsync(pipeline, reference, default);
            var failed = batch.ReadAsync(pipeline, $"surface::{Guid.NewGuid():D}", 1, 1, default, false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
            var first = await full;
            var second = await lean;
            Assert.Equal((1, 1, 3), (first.SpatialQueryCount, first.AoiHydrationAttempts, first.TotalCount));
            Assert.Equal((1, 0, 3), (second.SpatialQueryCount, second.AoiHydrationAttempts, second.TotalCount));
            Assert.Equal(ordered[0], Assert.Single(first.Items).PackageId);
            Assert.NotNull(first.Items[0].AoiJson);
            Assert.Equal(ordered[1], Assert.Single(second.Items).PackageId);
            Assert.Null(second.Items[0].AoiJson);
            Assert.Contains("rings", (await geometry).EsriJson);
            if (first.BatchSize == 4) { break; }
            Assert.True(attempt < 2, "Could not exercise a shared four-reader batch.");
        }
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            var polygon = coverage.GetWorkspaceGeometry(reference, default);
            var pages = repository.ReadWorkspacePackagePages([
                new(pipeline, polygon, 1, 2, default),
                new(pipeline, polygon, 1, 2, cancelled, false),
                new(pipeline, polygon, 1, 2, default, false),
                new(pipeline, polygon, 4, 1, default),
            ], out _);
            Assert.IsAssignableFrom<OperationCanceledException>(pages[1].Error);
            Assert.Equal(new[] { 1, 0, 1, 1 }, pages.Select(page => page.SpatialQueryCount));
            Assert.Equal(new[] { 2, 0, 0, 0 }, pages.Select(page => page.AoiHydrationAttempts));
            Assert.Equal(3, pages[3].TotalCount);
            Assert.Equal(pages[0].Items.Select(row => row with { AoiJson = null }), pages[2].Items);
            return true;
        });
        batch.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => batch.ReadAsync(pipeline, reference, 1, 1, default, false));
    }

    // Create a workspace, read its polygon, list it and try duplicate names and invalid geometry.
    // Expected: Creation returns 201 with a Location; reads expose the workspace, duplicates return 409 and invalid geometry returns 400.
    [Fact]
    public async Task Create_list_and_read_workspace_and_polygon() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var detail = await this.Client.GetFromJsonAsync<WorkspaceDetailResponse>($"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}");
        Assert.Equal(workspace.Id, detail!.Workspace.Id);
        Assert.Contains("rings", detail.EsriJSON);
        Assert.Single((await this.Client.GetFromJsonAsync<WorkspaceResponse[]>($"/v1/pipelines/{pipeline.Id}/workspaces"))!);
        Assert.Equal(HttpStatusCode.Conflict, (await this.Client.PostAsJsonAsync($"/v1/pipelines/{pipeline.Id}/workspaces", new { displayName = "Area", displayScale = new { maximumDisplayScale = 1, minimumDisplayScale = 2000 }, esriJSON = Geometry })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await this.Client.PostAsJsonAsync($"/v1/pipelines/{pipeline.Id}/workspaces", new { displayName = "Bad", displayScale = new { maximumDisplayScale = 1, minimumDisplayScale = 2000 }, esriJSON = "invalid" })).StatusCode);
    }

    [Fact]
    public async Task Workspace_overview_preserves_geometry_and_current_pipeline_scoped_memberships() {
        await this.CategoryAsync();
        var first = await this.PipelineAsync();
        var second = await this.PipelineAsync();
        var near = await this.WorkspaceAsync(first.Id, Geometry, "Near");
        var far = await this.WorkspaceAsync(first.Id, DistantGeometry, "Far");
        await this.WorkspaceAsync(second.Id, Geometry, "Other pipeline");
        var package = await this.PackageAsync();
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = first.Id });
        var legacyPath = $"/v1/pipelines/{first.Id}/workspaces/{near.Id}/packages";
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(legacyPath))!.TotalCount == 1);

        var overview = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(
            $"/v1/pipelines/{first.Id}/workspaces/overview?pageSize=20"))!;
        Assert.Equal(2, overview.TotalCount);
        Assert.Equal(2, overview.Items.Count);
        var firstItem = overview.Items.Single(item => item.Workspace.Id == near.Id);
        var secondItem = overview.Items.Single(item => item.Workspace.Id == far.Id);
        Assert.NotNull(firstItem.EsriJSON);
        Assert.NotNull(secondItem.EsriJSON);
        using (var document = JsonDocument.Parse(firstItem.EsriJSON)) {
            Assert.True(document.RootElement.TryGetProperty("rings", out _));
            Assert.True(document.RootElement.TryGetProperty("spatialReference", out _));
        }
        var legacyDetail = (await this.Client.GetFromJsonAsync<WorkspaceDetailResponse>(
            $"/v1/pipelines/{first.Id}/workspaces/{near.Id}"))!;
        Assert.Equal(legacyDetail.EsriJSON, firstItem.EsriJSON);
        var legacyMembership = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(legacyPath))!;
        Assert.Equal(legacyMembership.TotalCount, firstItem.Packages!.TotalCount);
        Assert.Equal(200, firstItem.Packages.PageSize);
        var member = Assert.Single(firstItem.Packages.Items);
        Assert.Equal(package.Id, member.PackageId);
        Assert.Equal(Assert.Single(legacyMembership.Items).Aoi.GetRawText(), member.Aoi.GetRawText());
        Assert.Equal(0, secondItem.Packages!.TotalCount);
        Assert.Empty(secondItem.Packages.Items);

        var other = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(
            $"/v1/pipelines/{second.Id}/workspaces/overview"))!;
        Assert.Single(other.Items);
        Assert.Empty(Assert.Single(other.Items).Packages!.Items);
        await this.CompareMembership($"/v1/pipelines/{second.Id}/workspaces/overview?page=1", true);
        await this.CompareMembership(legacyPath + "?page=1", false);
        var mapPath = $"/v1/packages/geometry?pipelineId={first.Id}&page=1&pageSize=200";
        var before = await this.Client.GetStringAsync(mapPath);
        await this.CompareMembership($"/v1/pipelines/{first.Id}/workspaces/overview?page=1", true);
        Assert.Equal(before, await this.Client.GetStringAsync(mapPath));
        await this.CompareMembership($"/v1/pipelines/{first.Id}/workspaces/{far.Id}/packages?page=1", false);
    }

    [Fact]
    public async Task Workspace_overview_pagination_is_bounded_and_matches_pipeline_order() {
        var pipeline = await this.PipelineAsync();
        var first = await this.WorkspaceAsync(pipeline.Id, Geometry, "First");
        var second = await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Second");
        var third = await this.WorkspaceAsync(pipeline.Id, Geometry, "Third");
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/overview";
        var pageOne = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(path + "?page=1&pageSize=2"))!;
        var pageTwo = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(path + "?page=2&pageSize=2"))!;
        var empty = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(path + "?page=3&pageSize=2"))!;
        Assert.Equal(new[] { first.Id, second.Id }, pageOne.Items.Select(item => item.Workspace.Id));
        Assert.Equal(third.Id, Assert.Single(pageTwo.Items).Workspace.Id);
        Assert.Equal(3, pageOne.TotalCount);
        Assert.Equal(3, pageTwo.TotalCount);
        Assert.Equal(2, pageOne.TotalPages);
        Assert.Empty(empty.Items);
        Assert.Equal(3, empty.TotalCount);
        await this.CompareMembership(path + "?page=3&pageSize=2", true);
        Assert.All(pageOne.Items.Concat(pageTwo.Items), item => {
            Assert.NotNull(item.EsriJSON);
            Assert.NotNull(item.Packages);
            Assert.Empty(item.Packages.Items);
        });
        Assert.Equal(HttpStatusCode.BadRequest, (await this.Client.GetAsync(path + "?pageSize=21")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await this.Client.GetAsync(path + "?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.GetAsync("/v1/pipelines/missing/workspaces/overview")).StatusCode);
    }

    [Fact]
    public async Task Cancelled_workspace_overview_read_does_not_affect_a_sibling_request() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetOverviewAsync(pipeline.Id, 1, 20, cancelled.Token));
        var valid = await service.GetOverviewAsync(pipeline.Id, 1, 20, CancellationToken.None);
        Assert.Equal(workspace.Id, Assert.Single(valid.Items).Workspace.Id);
        Assert.NotNull(valid.Items[0].EsriJSON);
        Assert.NotNull(valid.Items[0].Packages);
    }

    [Fact]
    public async Task Workspace_lock_claim_takeover_and_owner_only_release_persist_without_events() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var detailPath = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}";
        var path = detailPath + "/lock";
        var before = (await this.Client.GetFromJsonAsync<PipelineResponse>($"/v1/pipelines/{pipeline.Id}"))!;
        var polygon = (await this.Client.GetFromJsonAsync<WorkspaceDetailResponse>(detailPath))!.EsriJSON;
        this.User(@"PROD\B100001");

        using var initial = await this.Client.GetAsync(path);
        Assert.True(initial.Headers.CacheControl?.NoStore == true);
        using var initialJson = JsonDocument.Parse(await initial.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, initialJson.RootElement.GetProperty("owner").ValueKind);
        Assert.False(initialJson.RootElement.GetProperty("isOwnedByCurrentUser").GetBoolean());
        Assert.Null(await this.ReadOwnerColumn(workspace.Id));

        using var retired = await this.Client.PostAsync(detailPath, null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, retired.StatusCode);
        using var claimed = await this.Client.PostAsJsonAsync(path, new { expectedOwner = (string?)null });
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        var after = (await claimed.Content.ReadFromJsonAsync<PipelineResponse>())!;
        Assert.Equal(before.LastUpdatedUtc, after.LastUpdatedUtc);
        Assert.Equal("b100001", Assert.Single(after.Workspaces).Owner);
        Assert.Null(Assert.Single(after.Workspaces).LockedAtUtc);
        Assert.Equal("b100001", await this.ReadOwnerColumn(workspace.Id));
        using var retry = await this.Client.PostAsJsonAsync(path, new { expectedOwner = (string?)null });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var current = (await this.Client.GetFromJsonAsync<WorkspaceLockResponse>(path))!;
        Assert.Equal(new WorkspaceLockResponse(pipeline.Id, workspace.Id, "b100001", true), current);

        this.User(@"PROD\B100002");
        Assert.False((await this.Client.GetFromJsonAsync<WorkspaceLockResponse>(path))!.IsOwnedByCurrentUser);
        using var stale = await this.Client.PostAsJsonAsync(path, new { expectedOwner = (string?)null });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("b100001", await this.ReadOwnerColumn(workspace.Id));
        using var takeover = await this.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.OK, takeover.StatusCode);
        Assert.Equal("b100002", await this.ReadOwnerColumn(workspace.Id));

        this.User(@"PROD\B100001");
        using var denied = await this.Client.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal("b100002", await this.ReadOwnerColumn(workspace.Id));

        this.User(@"PROD\B100002");
        using var cleared = await this.Client.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var empty = (await cleared.Content.ReadFromJsonAsync<PipelineResponse>())!;
        Assert.Null(Assert.Single(empty.Workspaces).Owner);
        Assert.Equal(before.LastUpdatedUtc, empty.LastUpdatedUtc);
        Assert.Null(await this.ReadOwnerColumn(workspace.Id));
        using var repeated = await this.Client.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(polygon, (await this.Client.GetFromJsonAsync<WorkspaceDetailResponse>(detailPath))!.EsriJSON);
        Assert.Equal(new[] { typeof(PipelineEvents.V1.PipelineCreated), typeof(PipelineEvents.V1.WorkspaceAdded) },
            await this.ReadPipelineEventTypes(pipeline.Id));
        using var badId = await this.Client.PostAsync($"/v1/pipelines/{pipeline.Id}/workspaces/not-a-guid/lock", null);
        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
    }

    [Fact]
    public async Task Workspace_lock_competing_claims_compare_the_observed_owner_inside_the_transaction() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock";
        using var first = Claim(path, @"PROD\B100001", """{"expectedOwner":null}""");
        using var second = Claim(path, @"PROD\B100002", """{"expectedOwner":null}""");
        var responses = await Task.WhenAll(this.Client.SendAsync(first), this.Client.SendAsync(second));
        using var firstResult = responses[0];
        using var secondResult = responses[1];
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var winner = firstResult.StatusCode == HttpStatusCode.OK ? "b100001" : "b100002";
        var loser = winner == "b100001" ? "b100002" : "b100001";
        Assert.Equal(winner, await this.ReadOwnerColumn(workspace.Id));

        using var currentTakeover = Claim(path, @"PROD\" + loser, JsonSerializer.Serialize(new { expectedOwner = winner.ToUpperInvariant() }));
        using var taken = await this.Client.SendAsync(currentTakeover);
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        using var staleTakeover = Claim(path, @"PROD\" + winner, JsonSerializer.Serialize(new { expectedOwner = winner }));
        using var conflict = await this.Client.SendAsync(staleTakeover);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(loser, await this.ReadOwnerColumn(workspace.Id));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"expectedOwner\":12}")]
    [InlineData("{\"expectedOwner\":\"   \"}")]
    [InlineData("{\"expectedOwner\":null,\"expectedOwner\":null}")]
    [InlineData("{\"owner\":\"b100002\"}")]
    public async Task Workspace_lock_rejects_malformed_preconditions_and_caller_supplied_owners(string json) {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock";
        using var request = Claim(path, @"PROD\B100001", json);
        using var rejected = await this.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Null(await this.ReadOwnerColumn(workspace.Id));
    }

    [Fact]
    public async Task Workspace_lock_requires_policy_access_and_a_trusted_principal_account() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock";
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await this.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        this.User(@"PROD\B100001");
        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var disallowed = await this.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Forbidden, disallowed.StatusCode);
        this.Client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");

        foreach (var invalid in new[] { "b100001", @"OTHER\B100001", @"PROD\alice", @"PROD\PROD\B100001", @"PROD\B1234567890123456" }) {
            this.User(invalid);
            using var invalidClaim = await this.Client.PostAsync(path, null);
            Assert.Equal(HttpStatusCode.Unauthorized, invalidClaim.StatusCode);
            using var invalidRelease = await this.Client.DeleteAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, invalidRelease.StatusCode);
        }
        Assert.Null(await this.ReadOwnerColumn(workspace.Id));
    }

    [Fact]
    public async Task Workspace_lock_uses_the_retained_row_and_ignores_legacy_owners() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock";
        this.User(@"PROD\B100001");
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var stream = this.App.Services.GetRequiredService<StreamNameMap>().GetStreamName(new PipelineId(pipeline.Id));
        await store.AppendEvents(stream, ExpectedStreamVersion.Any, [
            new NewStreamEvent(Guid.NewGuid(), new PipelineEvents.V1.WorkspaceLocked(workspace.Id, "b999999", DateTimeOffset.UtcNow), new()),
        ], default);
        Assert.Null((await this.Client.GetFromJsonAsync<WorkspaceLockResponse>(path))!.Owner);
        using var claimed = await this.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);

        var options = this.App.Services.GetRequiredService<IOptions<DispatcherOptions>>();
        var logger = this.App.Services.GetRequiredService<ILogger<DispatchRepository>>();
        // Re-run schema preparation on the same retained DB and open a fresh connector.
        await using var reopened = new DispatchRepository(this.Runtime.Dispatcher, options, logger);
        var owners = await this.Runtime.Dispatcher.ExecuteAsync(() =>
            reopened.ReadWorkspaceOwners([(pipeline.Id, $"surface::{workspace.Id}")], default));
        Assert.Equal("b100001", Assert.Single(owners));
        Assert.Equal("b100001", await this.ReadOwnerColumn(workspace.Id));
    }

    [Fact]
    public async Task Unavailable_workspace_owner_preserves_overview_geometry_and_membership() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        await this.EditOwnerColumn(workspace.Id, "invalid");
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}";
        this.User(@"PROD\B100001");
        using var lockRead = await this.Client.GetAsync(path + "/lock");
        Assert.Equal(HttpStatusCode.InternalServerError, lockRead.StatusCode);
        using var claim = await this.Client.PostAsync(path + "/lock", null);
        Assert.Equal(HttpStatusCode.InternalServerError, claim.StatusCode);
        Assert.Equal("invalid", await this.ReadOwnerColumn(workspace.Id));

        using var overview = JsonDocument.Parse(await this.Client.GetStringAsync($"/v1/pipelines/{pipeline.Id}/workspaces/overview"));
        var item = overview.RootElement.GetProperty("items")[0];
        Assert.False(item.GetProperty("workspace").TryGetProperty("owner", out _));
        Assert.NotNull(item.GetProperty("esriJSON").GetString());
        Assert.Equal(0, item.GetProperty("packages").GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Workspace_lock_fails_when_the_registered_coverage_row_is_missing() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var repository = this.App.Services.GetRequiredService<DispatchRepository>();
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            repository.DeleteWorkspaceGeometry($"surface::{workspace.Id}");
            return true;
        });
        var overview = $"/v1/pipelines/{pipeline.Id}/workspaces/overview?page=1";
        await this.CompareMembership(overview, true);
        var unavailable = await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>(overview + "&includeAoi=false");
        Assert.Null(Assert.Single(unavailable!.Items).Packages);
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock";
        this.User(@"PROD\B100001");
        using var read = await this.Client.GetAsync(path);
        using var write = await this.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.InternalServerError, read.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, write.StatusCode);
        Assert.Equal(new[] { typeof(PipelineEvents.V1.PipelineCreated), typeof(PipelineEvents.V1.WorkspaceAdded) },
            await this.ReadPipelineEventTypes(pipeline.Id));
    }

    [Fact]
    public async Task Workspace_lock_rolls_back_an_edit_when_reading_the_response_snapshot_fails() {
        var pipeline = await this.PipelineAsync();
        var target = await this.WorkspaceAsync(pipeline.Id, Geometry, "Target");
        var sibling = await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Sibling");
        await this.EditOwnerColumn(sibling.Id, "invalid");
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{target.Id}/lock";
        this.User(@"PROD\B100001");
        using var rejected = await this.Client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
        Assert.Null(await this.ReadOwnerColumn(target.Id));
        Assert.Equal("invalid", await this.ReadOwnerColumn(sibling.Id));
    }

    [Fact]
    public async Task Workspace_lock_cancelled_before_the_database_edit_keeps_the_row_unlocked() {
        var pipeline = await this.PipelineAsync();
        var target = await this.WorkspaceAsync(pipeline.Id);
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SetLockAsync(pipeline.Id, target.Id, "b100001", true, default, cancellation.Token));
        Assert.Null(await this.ReadOwnerColumn(target.Id));
    }

    private static HttpRequestMessage Claim(string path, string user, string json) {
        var request = new HttpRequestMessage(HttpMethod.Post, path) {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(TestAuthentication.UserHeader, user);
        return request;
    }

    private Task<string?> ReadOwnerColumn(string id) => this.WithCoverageRow(id, false, row => row["locked_by"] switch {
        null or DBNull => null,
        string owner => owner,
        _ => throw new InvalidOperationException("Unexpected native Workspace owner value."),
    });
    private Task<bool> EditOwnerColumn(string id, string value) => this.WithCoverageRow(id, true, row => {
        row["locked_by"] = value;
        row.Store();
        return true;
    });

    private Task<T> WithCoverageRow<T>(string id, bool edit, Func<Row, T> action) => this.Runtime.Dispatcher.ExecuteAsync(() => {
        var database = Path.Combine(this.App.DirectoryPath, "s100ed17.geodatabase");
        using var connection = new Geodatabase(new MobileGeodatabaseConnectionPath(new Uri(database)));
        using var surface = connection.OpenDataset<FeatureClass>("surface");
        using var definition = surface.GetDefinition();
        T result = default!;
        void Read() {
            using var cursor = surface.Search(new QueryFilter {
                WhereClause = $"{definition.GetGlobalIDField()} = '{Guid.Parse(id).ToString("B").ToUpperInvariant()}'",
            }, false);
            Assert.True(cursor.MoveNext());
            using var row = cursor.Current;
            Assert.Equal("WorkspaceCoverage", row["code"]);
            result = action(row);
            Assert.False(cursor.MoveNext());
        }
        if (edit) { connection.ApplyEdits(Read); }
        else { Read(); }
        return result;
    });

    private async Task<Type[]> ReadPipelineEventTypes(string pipelineId) {
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var stream = this.App.Services.GetRequiredService<StreamNameMap>().GetStreamName(new PipelineId(pipelineId));
        var events = new List<Type>();
        await foreach (var item in store.ReadEvents(stream, new StreamReadPosition(0), 100, default)) {
            events.Add(item.Payload!.GetType());
        }
        return events.ToArray();
    }

    // Read and claim a workspace through another pipeline, and list workspaces for a missing pipeline.
    // Expected: Every request returns 404; a workspace is accessible only through its assigned pipeline.
    [Fact]
    public async Task Workspace_must_belong_to_the_requested_pipeline() {
        var first = await this.PipelineAsync();
        var second = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(first.Id);
        this.User(@"PROD\B100001");
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.PostAsync($"/v1/pipelines/{second.Id}/workspaces/{workspace.Id}/lock", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.GetAsync($"/v1/pipelines/{second.Id}/workspaces/{workspace.Id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.GetAsync($"/v1/pipelines/{second.Id}/workspaces/{workspace.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.GetAsync("/v1/pipelines/missing/workspaces")).StatusCode);
    }

    // Claim one of two workspaces and query current, explicit and unassigned owner filters.
    // Expected: Owner queries return the claimed workspace; unassigned returns the other, and conflicting filters return 400.
    [Fact]
    public async Task Workspace_filters_support_current_owner_explicit_owner_and_unassigned() {
        var pipeline = await this.PipelineAsync();
        var owned = await this.WorkspaceAsync(pipeline.Id);
        await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Unassigned");
        this.User(@"PROD\B100001");
        using var claimed = await this.Client.PostAsync($"/v1/pipelines/{pipeline.Id}/workspaces/{owned.Id}/lock", null);
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        await this.App.EventuallyAsync(async () => (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceListResponse>>("/v1/workspaces"))!.TotalCount == 2);
        foreach (var owner in new[] { "current", "b100001", @"PROD\B100001" }) {
            var page = await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceListResponse>>("/v1/workspaces?owner=" + Uri.EscapeDataString(owner));
            Assert.Equal(owned.Id, Assert.Single(page!.Items).Workspace.Id);
        }
        var detailPath = $"/v1/pipelines/{pipeline.Id}/workspaces/{owned.Id}";
        Assert.Equal("b100001", (await this.Client.GetFromJsonAsync<WorkspaceDetailResponse>(detailPath))!.Workspace.Owner);
        var listed = (await this.Client.GetFromJsonAsync<WorkspaceResponse[]>($"/v1/pipelines/{pipeline.Id}/workspaces"))!;
        Assert.Equal("b100001", Assert.Single(listed, w => w.Id == owned.Id).Owner);
        var pipelineList = (await this.Client.GetFromJsonAsync<PagedResponse<PipelineResponse>>("/v1/pipelines"))!;
        Assert.Equal("b100001", Assert.Single(Assert.Single(pipelineList.Items).Workspaces, w => w.Id == owned.Id).Owner);
        var overview = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceOverviewResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/overview"))!;
        Assert.Equal("b100001", Assert.Single(overview.Items, item => item.Workspace.Id == owned.Id).Workspace.Owner?.GetString());
        using var scope = this.App.Services.CreateScope();
        var reads = scope.ServiceProvider.GetRequiredService<IDataCatalogueReadService>();
        Assert.Equal("b100001", (await reads.GetWorkspaceAsync(pipeline.Id, owned.Id, default)).Workspace.Owner);
        Assert.Equal("b100001", Assert.Single((await reads.GetWorkspacesAsync(pipeline.Id, "current", null, @"PROD\B100001", 1, 1, default)).Items).Workspace.Owner);
        Assert.Equal("b100001", Assert.Single((await reads.GetPipelineAsync(pipeline.Id, default)).Workspaces, w => w.Id == owned.Id).Owner);
        Assert.Equal("b100001", Assert.Single(Assert.Single((await reads.GetPipelinesAsync(1, 1, default)).Items).Workspaces, w => w.Id == owned.Id).Owner);

        var unassigned = await this.Client.GetFromJsonAsync<PagedResponse<WorkspaceListResponse>>($"/v1/workspaces?pipelineId={pipeline.Id}&unassigned=true");
        Assert.Null(Assert.Single(unassigned!.Items).Workspace.Owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await this.Client.GetAsync("/v1/workspaces?owner=current&unassigned=true")).StatusCode);
    }

    // Assign a package to two pipelines, inspect AOI intersections, remove bindings and restore one.
    // Expected: Only intersecting workspaces match; removal returns 204, restoration reuses the binding ID and pipeline filters reflect each change.
    [Fact]
    public async Task Assign_remove_and_restore_pipeline_bindings_and_intersections() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var first = await this.PipelineAsync();
        var second = await this.PipelineAsync();
        var matching = await this.WorkspaceAsync(first.Id);
        await this.WorkspaceAsync(first.Id, DistantGeometry, "Elsewhere");
        this.User(@"PROD\B100001");
        using var claimed = await this.Client.PostAsync($"/v1/pipelines/{first.Id}/workspaces/{matching.Id}/lock", null);
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        this.User(@"PROD\alice");
        var request = new { packageId = package.Id, pipelineId = first.Id };
        var binding = await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", request);
        Assert.Equal(matching.Id, Assert.Single(binding.Workspaces).Id);
        Assert.Equal("b100001", Assert.Single(binding.Workspaces).Owner);
        Assert.Equal(binding.Id, (await this.Client.GetFromJsonAsync<BindingResponse>("/v1/dispatcher/bindings/" + Uri.EscapeDataString(binding.Id)))!.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await this.Client.PostAsJsonAsync("/v1/dispatcher/bindings", request)).StatusCode);
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = second.Id });
        Assert.Equal(2, (await this.Client.GetFromJsonAsync<BindingResponse[]>("/v1/dispatcher/bindings?packageId=" + package.Id))!.Length);
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync("?pipelineId=" + first.Id)).TotalCount == 1);
        var intersecting = await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>($"/v1/pipelines/{first.Id}/workspaces/{matching.Id}/packages");
        var item = Assert.Single(intersecting!.Items);
        Assert.Equal(package.Id, item.PackageId);
        var geometry = (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"/v1/packages/{package.Id}/geometry"))!;
        Assert.Equal(geometry.Aoi!.Value.GetRawText(), item.Aoi.GetRawText());
        var path = "/v1/dispatcher/bindings/" + Uri.EscapeDataString(binding.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await this.Client.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await this.Client.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.GetAsync(path)).StatusCode);
        Assert.Empty((await this.PackagesAsync("?pipelineId=" + first.Id)).Items);
        Assert.Single((await this.PackagesAsync("?pipelineId=" + second.Id)).Items);
        Assert.Empty((await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>($"/v1/pipelines/{first.Id}/workspaces/{matching.Id}/packages"))!.Items);
        var restored = await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", request);
        Assert.Equal(binding.Id, restored.Id);
        Assert.Single((await this.PackagesAsync("?hasPipeline=true")).Items);
        await this.Client.DeleteAsync(path);
        var other = (await this.Client.GetFromJsonAsync<BindingResponse[]>("/v1/dispatcher/bindings?packageId=" + package.Id))!.Single();
        await this.Client.DeleteAsync("/v1/dispatcher/bindings/" + Uri.EscapeDataString(other.Id));
        Assert.Single((await this.PackagesAsync("?hasPipeline=false")).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.PostAsJsonAsync("/v1/dispatcher/bindings", new { packageId = "missing", pipelineId = first.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.DeleteAsync("/v1/dispatcher/bindings/missing")).StatusCode);
    }

    [Fact]
    public async Task Binding_reads_keep_order_and_recalculate_current_AOI_intersections() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var first = await this.PipelineAsync();
        var intersecting = await this.WorkspaceAsync(first.Id, Geometry, "Intersecting");
        var distantWorkspace = await this.WorkspaceAsync(first.Id, DistantGeometry, "Elsewhere");
        var alsoIntersecting = await this.WorkspaceAsync(first.Id, Geometry, "Intersecting again");
        var second = await this.PipelineAsync();
        var secondWorkspace = await this.WorkspaceAsync(second.Id, DistantGeometry, "Second pipeline area");
        var emptyPipeline = await this.PipelineAsync();

        var firstBinding = await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = first.Id });
        var secondBinding = await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = second.Id });
        var emptyBinding = await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = emptyPipeline.Id });
        Assert.Empty(emptyBinding.Workspaces);
        Assert.Equal(new[] { intersecting.Id, alsoIntersecting.Id }, firstBinding.Workspaces.Select(workspace => workspace.Id));
        Assert.Empty(secondBinding.Workspaces);

        var path = "/v1/dispatcher/bindings?packageId=" + package.Id;
        var before = (await this.Client.GetFromJsonAsync<BindingResponse[]>(path))!;
        Assert.Equal(new[] { intersecting.Id, alsoIntersecting.Id }, before.Single(binding => binding.PipelineId == first.Id).Workspaces.Select(workspace => workspace.Id));
        Assert.Empty(before.Single(binding => binding.PipelineId == second.Id).Workspaces);
        Assert.Empty(before.Single(binding => binding.PipelineId == emptyPipeline.Id).Workspaces);

        // Moving the AOI must exclude historical matches and select only the distant Workspace
        // in each bound Pipeline, while leaving the Pipeline without Workspaces empty.
        using var replaced = await this.Client.PutAsJsonAsync($"/v1/packages/{package.Id}/geometry", new { aoi = DistantGeometry, points = DistantDetailPoints });
        await AssertGeometryReplacementSucceededAsync(replaced);
        var after = (await this.Client.GetFromJsonAsync<BindingResponse[]>(path))!;
        Assert.Equal(new[] { distantWorkspace.Id }, after.Single(binding => binding.PipelineId == first.Id).Workspaces.Select(workspace => workspace.Id));
        Assert.Equal(new[] { secondWorkspace.Id }, after.Single(binding => binding.PipelineId == second.Id).Workspaces.Select(workspace => workspace.Id));
        Assert.Empty(after.Single(binding => binding.PipelineId == emptyPipeline.Id).Workspaces);
    }

    [Fact]
    public async Task Cancelled_intersection_read_does_not_enter_the_ArcGIS_queue() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        await this.WorkspaceAsync(pipeline.Id);
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetIntersectionsAsync(package.Id, pipeline.Id, cancelled.Token));
    }

    [Fact]
    public async Task Workspace_packages_recalculate_membership_after_AOI_replacement_and_preserve_pipeline_scope() {
        await this.CategoryAsync();
        var first = await this.PipelineAsync();
        var second = await this.PipelineAsync();
        var firstWorkspace = await this.WorkspaceAsync(first.Id);
        var secondWorkspace = await this.WorkspaceAsync(second.Id);
        var firstPackage = await this.PackageAsync();
        var secondPackage = await this.PackageAsync();
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = firstPackage.Id, pipelineId = first.Id });
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = secondPackage.Id, pipelineId = second.Id });

        var firstPath = $"/v1/pipelines/{first.Id}/workspaces/{firstWorkspace.Id}/packages";
        var secondPath = $"/v1/pipelines/{second.Id}/workspaces/{secondWorkspace.Id}/packages";
        // The subscription projection is asynchronous; wait for the created Packages to be visible.
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPath))!.TotalCount == 1
            && (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(secondPath))!.TotalCount == 1);
        var before = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPath))!;
        Assert.Equal(firstPackage.Id, Assert.Single(before.Items).PackageId);
        Assert.Equal(1, before.TotalCount);
        Assert.Equal(secondPackage.Id, Assert.Single((await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(secondPath))!.Items).PackageId);
        Assert.Equal(HttpStatusCode.NotFound, (await this.Client.GetAsync($"/v1/pipelines/{second.Id}/workspaces/{firstWorkspace.Id}/packages")).StatusCode);

        // The new AOI is derived from distant detail points, not from any retained historical row.
        using var replaced = await this.Client.PutAsJsonAsync($"/v1/packages/{firstPackage.Id}/geometry", new { aoi = DistantGeometry, points = DistantDetailPoints });
        await AssertGeometryReplacementSucceededAsync(replaced);
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPath))!.TotalCount == 0);
        var distant = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPath))!;
        Assert.Equal(0, distant.TotalCount);
        Assert.Empty(distant.Items);
        Assert.Equal(secondPackage.Id, Assert.Single((await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(secondPath))!.Items).PackageId);

        using var restored = await this.Client.PutAsJsonAsync($"/v1/packages/{firstPackage.Id}/geometry", new { aoi = Geometry, points = OriginalDetailPoints });
        await AssertGeometryReplacementSucceededAsync(restored);
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPath))!.TotalCount == 1);
        var current = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPath))!;
        var item = Assert.Single(current.Items);
        Assert.Equal(firstPackage.Id, item.PackageId);
        var geometry = (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"/v1/packages/{firstPackage.Id}/geometry"))!;
        Assert.Equal(geometry.Aoi!.Value.GetRawText(), item.Aoi.GetRawText());
    }

    [Fact]
    public async Task Cancelled_workspace_packages_read_does_not_enter_the_ArcGIS_queue() {
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetPackagesAsync(pipeline.Id, workspace.Id, 1, 200, cancelled.Token));
    }

    [Fact]
    public async Task Workspace_packages_return_current_AOIs_with_stable_pagination() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var packageIds = new List<string>();
        for (var index = 0; index < 3; index++) {
            var package = await this.PackageAsync();
            packageIds.Add(package.Id);
            await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        }
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        await this.App.EventuallyAsync(async () => (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path))!.TotalCount == 3);
        var ordered = packageIds.Order(StringComparer.Ordinal).ToArray();
        for (var page = 1; page <= 3; page++) {
            var result = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path + $"?page={page}&pageSize=1"))!;
            Assert.Equal(3, result.TotalCount);
            var item = Assert.Single(result.Items);
            Assert.Equal(ordered[page - 1], item.PackageId);
            Assert.Equal(JsonValueKind.Object, item.Aoi.ValueKind);
            Assert.True(item.Aoi.TryGetProperty("spatialReference", out _));
        }
        var empty = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path + "?page=4&pageSize=1"))!;
        Assert.Equal(3, empty.TotalCount);
        Assert.Empty(empty.Items);
        var id = ordered[0];
        using var replaced = await this.Client.PutAsJsonAsync($"/v1/packages/{id}/geometry", new { aoi = Geometry, points = "{\"points\":[[12.4,55.4],[12.6,55.6]],\"spatialReference\":{\"wkid\":4326}}" });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var current = (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"/v1/packages/{id}/geometry"))!;
        await this.App.EventuallyAsync(async () => {
            var result = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path + "?pageSize=1"))!;
            return result.Items.Count == 1 && result.Items[0].Aoi.GetRawText() == current.Aoi!.Value.GetRawText();
        });
    }

    [Fact]
    public async Task Concurrent_workspace_package_reads_isolate_pipelines_and_empty_memberships() {
        await this.CategoryAsync();
        var first = await this.PipelineAsync();
        var second = await this.PipelineAsync();
        var firstNear = await this.WorkspaceAsync(first.Id);
        var firstFar = await this.WorkspaceAsync(first.Id, DistantGeometry, "First distant");
        var secondNear = await this.WorkspaceAsync(second.Id);
        var secondFar = await this.WorkspaceAsync(second.Id, DistantGeometry, "Second distant");
        var nearPackage = await this.PackageAsync();
        var farPackage = await this.PackageAsync(DistantGeometry);
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = nearPackage.Id, pipelineId = first.Id });
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = farPackage.Id, pipelineId = second.Id });

        var urls = new[] {
            $"/v1/pipelines/{first.Id}/workspaces/{firstNear.Id}/packages?page=1&pageSize=1",
            $"/v1/pipelines/{first.Id}/workspaces/{firstFar.Id}/packages?page=1&pageSize=1",
            $"/v1/pipelines/{second.Id}/workspaces/{secondNear.Id}/packages?page=1&pageSize=1",
            $"/v1/pipelines/{second.Id}/workspaces/{secondFar.Id}/packages?page=1&pageSize=1",
        };
        await this.App.EventuallyAsync(async () => {
            var pages = await Task.WhenAll(urls.Select(url => this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(url)));
            return pages[0]!.TotalCount == 1 && pages[1]!.TotalCount == 0
                && pages[2]!.TotalCount == 0 && pages[3]!.TotalCount == 1;
        });

        // Repeat a full burst: all four HTTP results must retain their own Pipeline and AOI.
        var results = await Task.WhenAll(urls.Select(url => this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(url)));
        Assert.Equal(nearPackage.Id, Assert.Single(results[0]!.Items).PackageId);
        Assert.Empty(results[1]!.Items);
        Assert.Empty(results[2]!.Items);
        Assert.Equal(farPackage.Id, Assert.Single(results[3]!.Items).PackageId);
        Assert.All(results, result => {
            Assert.Equal(1, result!.Page);
            Assert.Equal(1, result.PageSize);
        });
        Assert.True(results[0]!.Items[0].Aoi.TryGetProperty("spatialReference", out _));
        Assert.True(results[3]!.Items[0].Aoi.TryGetProperty("spatialReference", out _));
    }

    [Fact]
    public async Task Concurrent_workspace_package_pages_preserve_order_and_failed_request_isolation() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var packageIds = new List<string>();
        for (var index = 0; index < 3; index++) {
            var package = await this.PackageAsync();
            packageIds.Add(package.Id);
            await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        }
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path))!.TotalCount == 3);

        var results = await Task.WhenAll(Enumerable.Range(1, 4).Select(page =>
            this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path + $"?page={page}&pageSize=1")));
        var ordered = packageIds.Order(StringComparer.Ordinal).ToArray();
        for (var index = 0; index < 3; index++) {
            Assert.Equal(3, results[index]!.TotalCount);
            Assert.Equal(index + 1, results[index]!.Page);
            Assert.Equal(ordered[index], Assert.Single(results[index]!.Items).PackageId);
        }
        Assert.Equal(3, results[3]!.TotalCount);
        Assert.Empty(results[3]!.Items);
        for (var page = 1; page <= 4; page++) {
            await this.CompareMembership(path + $"?page={page}&pageSize=1", false);
        }
        await this.AssertMixedReads(pipeline.Id, workspace.Id, ordered);

        // A rejected Workspace request must not invalidate a concurrent valid page.
        var missing = this.Client.GetAsync($"/v1/pipelines/{pipeline.Id}/workspaces/{Guid.NewGuid():D}/packages");
        var validTask = this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path + "?page=2&pageSize=1");
        using var missingResult = await missing;
        var valid = await validTask;
        Assert.Equal(HttpStatusCode.NotFound, missingResult.StatusCode);
        Assert.Equal(ordered[1], Assert.Single(valid!.Items).PackageId);
    }

    [Fact]
    public async Task Cancelling_one_queued_workspace_package_read_keeps_another_request_valid() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path))!.TotalCount == 1);

        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        // Hold the shared dispatcher briefly so cancellation happens while a read is pending.
        // A sibling read must still complete after that dispatcher work is released.
        var blocked = this.Runtime.Dispatcher.ExecuteAsync(() => {
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(5));
        });
        try {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
            using var cancelled = new CancellationTokenSource();
            using var scope = this.App.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
            var canceledRead = service.GetPackagesAsync(pipeline.Id, workspace.Id, 1, 1, cancelled.Token, includeAoi: false);
            var validRead = service.GetPackagesAsync(pipeline.Id, workspace.Id, 1, 1, CancellationToken.None);
            await Task.Delay(20);
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledRead);
            release.Set();
            Assert.True(await blocked);
            Assert.Equal(package.Id, Assert.Single((await validRead).Items).PackageId);
        }
        finally {
            release.Set();
            await blocked;
        }
    }

    [Fact]
    public async Task Concurrent_workspace_details_and_package_memberships_preserve_pipeline_scoping() {
        await this.CategoryAsync();
        var first = await this.PipelineAsync();
        var second = await this.PipelineAsync();
        var firstWorkspace = await this.WorkspaceAsync(first.Id, Geometry, "First workspace");
        var secondWorkspace = await this.WorkspaceAsync(second.Id, DistantGeometry, "Second workspace");
        var firstPackage = await this.PackageAsync();
        var secondPackage = await this.PackageAsync(DistantGeometry);
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = firstPackage.Id, pipelineId = first.Id });
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = secondPackage.Id, pipelineId = second.Id });

        var firstDetailUrl = $"/v1/pipelines/{first.Id}/workspaces/{firstWorkspace.Id}";
        var secondDetailUrl = $"/v1/pipelines/{second.Id}/workspaces/{secondWorkspace.Id}";
        var firstPackagesUrl = firstDetailUrl + "/packages?page=1&pageSize=1";
        var secondPackagesUrl = secondDetailUrl + "/packages?page=1&pageSize=1";
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPackagesUrl))!.TotalCount == 1
            && (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(secondPackagesUrl))!.TotalCount == 1);

        // Start both kinds of reads together so each request retains its own
        // Pipeline context even when geometry and membership share an STA batch.
        var firstDetailTask = this.Client.GetFromJsonAsync<WorkspaceDetailResponse>(firstDetailUrl);
        var firstPackagesTask = this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(firstPackagesUrl);
        var secondDetailTask = this.Client.GetFromJsonAsync<WorkspaceDetailResponse>(secondDetailUrl);
        var secondPackagesTask = this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(secondPackagesUrl);
        await Task.WhenAll(firstDetailTask, firstPackagesTask, secondDetailTask, secondPackagesTask);

        Assert.Equal(firstWorkspace.Id, (await firstDetailTask)!.Workspace.Id);
        Assert.Equal(secondWorkspace.Id, (await secondDetailTask)!.Workspace.Id);
        using (var firstJson = JsonDocument.Parse((await firstDetailTask)!.EsriJSON)) {
            Assert.True(firstJson.RootElement.TryGetProperty("rings", out _));
            Assert.True(firstJson.RootElement.TryGetProperty("spatialReference", out _));
        }
        using (var secondJson = JsonDocument.Parse((await secondDetailTask)!.EsriJSON)) {
            Assert.True(secondJson.RootElement.TryGetProperty("rings", out _));
            Assert.True(secondJson.RootElement.TryGetProperty("spatialReference", out _));
        }
        Assert.Equal(firstPackage.Id, Assert.Single((await firstPackagesTask)!.Items).PackageId);
        Assert.Equal(secondPackage.Id, Assert.Single((await secondPackagesTask)!.Items).PackageId);

        // Invalid ownership must still fail before entering the shared read batch.
        var missing = this.Client.GetAsync($"/v1/pipelines/{first.Id}/workspaces/{secondWorkspace.Id}");
        var valid = this.Client.GetFromJsonAsync<WorkspaceDetailResponse>(firstDetailUrl);
        using var missingResult = await missing;
        Assert.Equal(HttpStatusCode.NotFound, missingResult.StatusCode);
        Assert.Equal(firstWorkspace.Id, (await valid)!.Workspace.Id);
    }

    [Fact]
    public async Task Cancelled_workspace_detail_read_does_not_cancel_a_sibling_package_read() {
        await this.CategoryAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var package = await this.PackageAsync();
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        var path = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        await this.App.EventuallyAsync(async () =>
            (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(path))!.TotalCount == 1);

        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var blocked = this.Runtime.Dispatcher.ExecuteAsync(() => {
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(5));
        });
        try {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
            using var cancelled = new CancellationTokenSource();
            using var scope = this.App.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
            var canceledRead = service.GetWorkspaceAsync(pipeline.Id, workspace.Id, cancelled.Token);
            var validRead = service.GetPackagesAsync(pipeline.Id, workspace.Id, 1, 1, CancellationToken.None);
            await Task.Delay(20);
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledRead);
            release.Set();
            Assert.True(await blocked);
            Assert.Equal(package.Id, Assert.Single((await validRead).Items).PackageId);
        }
        finally {
            release.Set();
            await blocked;
        }
    }

    [Fact]
    public async Task Multiple_concurrent_workspace_detail_reads_preserve_distinct_geometries() {
        var pipeline = await this.PipelineAsync();
        var first = await this.WorkspaceAsync(pipeline.Id, Geometry, "West");
        var second = await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "East");
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetWorkspaceAsync(pipeline.Id, first.Id, cancelled.Token));

        var firstTask = service.GetWorkspaceAsync(pipeline.Id, first.Id, CancellationToken.None);
        var secondTask = service.GetWorkspaceAsync(pipeline.Id, second.Id, CancellationToken.None);
        var repeatTask = service.GetWorkspaceAsync(pipeline.Id, first.Id, CancellationToken.None);
        await Task.WhenAll(firstTask, secondTask, repeatTask);
        Assert.Equal(first.Id, (await firstTask).Workspace.Id);
        Assert.Equal(second.Id, (await secondTask).Workspace.Id);
        Assert.Equal((await firstTask).EsriJSON, (await repeatTask).EsriJSON);
        Assert.NotEqual((await firstTask).EsriJSON, (await secondTask).EsriJSON);
    }

    private const string DistantDetailPoints = "{\"points\":[[7.2,55.2],[7.8,55.8]],\"spatialReference\":{\"wkid\":4326}}";
    private const string OriginalDetailPoints = "{\"points\":[[12.2,55.2],[12.8,55.8]],\"spatialReference\":{\"wkid\":4326}}";

    private static async Task AssertGeometryReplacementSucceededAsync(HttpResponseMessage response) {
        // Include the server's validation response so a future contract change is diagnosable from test output.
        var error = response.StatusCode == HttpStatusCode.OK ? null : await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"Expected HTTP 200 OK for package geometry replacement, got {(int)response.StatusCode} {response.StatusCode}. Response: {error}");
    }
}
