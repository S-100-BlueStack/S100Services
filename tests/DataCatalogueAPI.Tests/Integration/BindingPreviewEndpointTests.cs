using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArcGIS.Core.Data;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Events;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Eventuous;
using Microsoft.Extensions.DependencyInjection;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class BindingPreviewEndpointTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    private const string Bindings = "/v1/dispatcher/bindings";
    private const string Multipart = """
        {"rings":[[[12,55],[12,56],[13,56],[13,55],[12,55]],[[12.4,55.4],[12.6,55.4],[12.6,55.6],[12.4,55.6],[12.4,55.4]],[[14,55],[14,56],[15,56],[15,55],[14,55]]],"spatialReference":{"wkid":4326}}
        """;
    private const string Boundary = """
        {"rings":[[[13,55],[13,56],[14,56],[14,55],[13,55]]],"spatialReference":{"wkid":4326}}
        """;
    private const string DistantPoints = """{"points":[[7.2,55.2],[7.8,55.8]],"spatialReference":{"wkid":4326}}""";

    [Fact]
    public async Task Unassigned_preview_returns_complete_polygons_in_pipeline_order_and_matches_saved_binding() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        var other = await this.PipelineAsync();
        var expected = new List<WorkspaceResponse> {
            await this.WorkspaceAsync(pipeline.Id, Multipart, "Multipart with hole"),
        };
        await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Nonmatching");
        expected.Add(await this.WorkspaceAsync(pipeline.Id, Boundary, "Shared boundary"));
        for (var index = 0; index < 20; index++) {
            expected.Add(await this.WorkspaceAsync(pipeline.Id, Geometry, $"Match {index}"));
        }
        var otherMatch = await this.WorkspaceAsync(other.Id, Geometry, "Other pipeline");

        var preview = await this.Preview(package.Id, pipeline.Id);
        Assert.Equal(expected.Select(item => item.Id), preview.Workspaces.Select(item => item.Id));
        Assert.Equal(expected.Select(item => item.DisplayName), preview.Workspaces.Select(item => item.DisplayName));
        Assert.Equal(22, preview.Workspaces.Count);
        Assert.Equal(22, preview.Workspaces.Select(item => item.Id).Distinct().Count());
        Assert.True(JsonElement.DeepEquals(await this.Aoi(package.Id), preview.Aoi));
        AssertPolygon(preview.Aoi);
        foreach (var match in preview.Workspaces) {
            var detail = (await this.Client.GetFromJsonAsync<WorkspaceDetailResponse>($"/v1/pipelines/{pipeline.Id}/workspaces/{match.Id}"))!;
            using var geometry = JsonDocument.Parse(detail.EsriJSON);
            AssertPolygon(match.Geometry);
            Assert.True(JsonElement.DeepEquals(geometry.RootElement, match.Geometry));
        }
        Assert.Equal(3, preview.Workspaces[0].Geometry.GetProperty("rings").GetArrayLength());
        Assert.Equal(otherMatch.Id, Assert.Single((await this.Preview(package.Id, other.Id)).Workspaces).Id);

        using var wire = JsonDocument.Parse(await this.Client.GetStringAsync(PreviewPath(package.Id, pipeline.Id)));
        Assert.Equal(new[] { "aoi", "packageId", "pipelineId", "workspaces" }, wire.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.All(wire.RootElement.GetProperty("workspaces").EnumerateArray(), item =>
            Assert.Equal(new[] { "displayName", "geometry", "id" }, item.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)));
        var assigned = await this.App.CreateAsync<BindingResponse>(Bindings, new { packageId = package.Id, pipelineId = pipeline.Id });
        Assert.Equal(expected.Select(item => item.Id), assigned.Workspaces.Select(item => item.Id));
        var saved = (await this.Client.GetFromJsonAsync<BindingResponse>($"{Bindings}/{assigned.Id}"))!;
        Assert.Equal(expected.Select(item => item.Id), saved.Workspaces.Select(item => item.Id));
    }

    [Fact]
    public async Task Empty_and_nonintersecting_pipelines_return_the_verified_aoi_and_empty_array() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var empty = await this.PipelineAsync();
        var distant = await this.PipelineAsync();
        await this.WorkspaceAsync(distant.Id, DistantGeometry);
        var aoi = await this.Aoi(package.Id);
        foreach (var pipeline in new[] { empty, distant }) {
            var result = await this.Preview(package.Id, pipeline.Id);
            Assert.Empty(result.Workspaces);
            Assert.True(JsonElement.DeepEquals(aoi, result.Aoi));
            using var json = JsonDocument.Parse(await this.Client.GetStringAsync(PreviewPath(package.Id, pipeline.Id)));
            Assert.Equal(JsonValueKind.Array, json.RootElement.GetProperty("workspaces").ValueKind);
            Assert.Equal(0, json.RootElement.GetProperty("workspaces").GetArrayLength());
        }
    }

    [Fact]
    public async Task Repeated_preview_does_not_create_restore_or_modify_bindings_events_geometry_or_ownership() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var lockPath = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock";
        this.User(@"PROD\B100001");
        using var claimed = await this.Client.PostAsync(lockPath, null);
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        var bindingId = $"{package.Id}::{pipeline.Id}";
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var streams = this.App.Services.GetRequiredService<StreamNameMap>();
        var packageStream = streams.GetStreamName(new PackageId(package.Id));
        var pipelineStream = streams.GetStreamName(new PipelineId(pipeline.Id));
        var bindingStream = streams.GetStreamName(new BindingId(bindingId));
        var assignmentIndex = this.App.Services.GetRequiredService<PipelineAssignmentIndex>();
        var rowCount = await this.CountGeometryRows();
        var owner = (await this.Client.GetFromJsonAsync<WorkspaceLockResponse>(lockPath))!.Owner;
        Assert.Equal("b100001", owner);

        await AssertUnchanged(false, false);
        var binding = await this.App.CreateAsync<BindingResponse>(Bindings, new { packageId = package.Id, pipelineId = pipeline.Id });
        Assert.Equal(bindingId, binding.Id);
        await AssertUnchanged(true, true);
        using var removed = await this.Client.DeleteAsync($"{Bindings}/{binding.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await AssertUnchanged(true, false);
        using var inactive = await this.Client.GetAsync($"{Bindings}/{binding.Id}");
        Assert.Equal(HttpStatusCode.NotFound, inactive.StatusCode);

        async Task AssertUnchanged(bool bindingExists, bool active) {
            Assert.Equal(bindingExists, await store.StreamExists(bindingStream, default));
            var beforePackage = await this.EventIds(packageStream);
            var beforePipeline = await this.EventIds(pipelineStream);
            var beforeBinding = bindingExists ? await this.EventIds(bindingStream) : Array.Empty<Guid>();
            var historyPath = $"/v1/packages/{package.Id}/history?contractVersion=3";
            var beforeHistory = await this.Client.GetStringAsync(historyPath);
            var beforeBindings = await this.Client.GetStringAsync($"{Bindings}?packageId={package.Id}");
            Assert.Equal(active, assignmentIndex.Contains(package.Id, pipeline.Id));

            for (var index = 0; index < 3; index++) {
                Assert.Equal(workspace.Id, Assert.Single((await this.Preview(package.Id, pipeline.Id)).Workspaces).Id);
            }
            Assert.Equal(bindingExists, await store.StreamExists(bindingStream, default));
            if (bindingExists) { Assert.Equal(beforeBinding, await this.EventIds(bindingStream)); }
            Assert.Equal(beforePackage, await this.EventIds(packageStream));
            Assert.Equal(beforePipeline, await this.EventIds(pipelineStream));
            Assert.Equal(beforeHistory, await this.Client.GetStringAsync(historyPath));
            Assert.Equal(beforeBindings, await this.Client.GetStringAsync($"{Bindings}?packageId={package.Id}"));
            Assert.Equal(active, assignmentIndex.Contains(package.Id, pipeline.Id));
            Assert.Equal(rowCount, await this.CountGeometryRows());
            Assert.Equal(owner, (await this.Client.GetFromJsonAsync<WorkspaceLockResponse>(lockPath))!.Owner);
        }
    }

    [Fact]
    public async Task Current_aoi_replacement_and_detail_only_patch_keep_preview_consistent_with_stored_geometry() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var package = await this.PackageAsync(category: "GeneralSubmission");
        var pipeline = await this.PipelineAsync();
        var near = await this.WorkspaceAsync(pipeline.Id, Geometry, "Near");
        var far = await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Far");
        var path = $"/v1/packages/{package.Id}/geometry";
        Assert.Equal(near.Id, Assert.Single((await this.Preview(package.Id, pipeline.Id)).Workspaces).Id);

        // The legacy PUT still calculates coverage from the supplied details.
        using var put = await this.Client.PutAsJsonAsync(path, new { aoi = DistantGeometry, points = DistantPoints });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var moved = await this.Preview(package.Id, pipeline.Id);
        Assert.Equal(far.Id, Assert.Single(moved.Workspaces).Id);
        Assert.True(JsonElement.DeepEquals(await this.Aoi(package.Id), moved.Aoi));
        var movedRef = (await this.PackageStateAsync(package.Id)).GeometryRef;

        using (var context = JsonDocument.Parse(await this.Client.GetStringAsync(path + "?includeEditContext=true"))) {
            var revision = context.RootElement.GetProperty("geometryEditContext").GetProperty("editRevision").GetString();
            var body = JsonSerializer.Serialize(new { expectedRevision = revision, detailedGeometry = new { points = new { mode = "clear" } } });
            using var patch = await this.Client.PatchAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }
        Assert.Equal(movedRef, (await this.PackageStateAsync(package.Id)).GeometryRef);
        var afterDetails = await this.Preview(package.Id, pipeline.Id);
        Assert.True(JsonElement.DeepEquals(moved.Aoi, afterDetails.Aoi));
        Assert.Equal(far.Id, Assert.Single(afterDetails.Workspaces).Id);

        using (var context = JsonDocument.Parse(await this.Client.GetStringAsync(path + "?includeEditContext=true"))) {
            var revision = context.RootElement.GetProperty("geometryEditContext").GetProperty("editRevision").GetString();
            var body = JsonSerializer.Serialize(new { expectedRevision = revision, aoi = new { mode = "restoreOriginal" } });
            using var patch = await this.Client.PatchAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }
        var restored = await this.Preview(package.Id, pipeline.Id);
        Assert.Equal(near.Id, Assert.Single(restored.Workspaces).Id);
        Assert.True(JsonElement.DeepEquals(await this.Aoi(package.Id), restored.Aoi));
    }

    [Fact]
    public async Task Pending_native_preview_and_intervening_event_use_one_captured_aoi_reference() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        var near = await this.WorkspaceAsync(pipeline.Id, Geometry, "Near");
        var far = await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Far");
        var old = await this.PackageStateAsync(package.Id);
        var oldAoi = await this.Aoi(package.Id);
        using var put = await this.Client.PutAsJsonAsync($"/v1/packages/{package.Id}/geometry", new { aoi = DistantGeometry, points = DistantPoints });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var newAoi = await this.Aoi(package.Id);
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var stream = this.App.Services.GetRequiredService<StreamNameMap>().GetStreamName(new PackageId(package.Id));
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var blocked = this.Runtime.Dispatcher.ExecuteAsync(() => {
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(10));
        });
        Task<BindingPreviewResponse>? pending = null;
        try {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
            pending = service.GetBindingPreviewAsync(package.Id, pipeline.Id, default);
            Assert.False(pending.IsCompleted);
            // Both referenced AOIs belong to this Package and remain in storage.
            // Advance the event stream while the native calculation cannot run.
            await store.AppendEvents(stream, ExpectedStreamVersion.Any, [
                new NewStreamEvent(Guid.NewGuid(), new PackagesEvents.V1.GeometryReplaced(old.GeometryRef!, old.DetailedGeometry ?? new(null, null, null), DateTimeOffset.UtcNow), new()),
            ], default);
            release.Set();
            Assert.True(await blocked);
            var snapshot = await pending;
            // Captured state may be stale; AOI and matches must never be mixed.
            var matched = Assert.Single(snapshot.Workspaces);
            if (JsonElement.DeepEquals(snapshot.Aoi, newAoi)) { Assert.Equal(far.Id, matched.Id); }
            else {
                Assert.True(JsonElement.DeepEquals(snapshot.Aoi, oldAoi));
                Assert.Equal(near.Id, matched.Id);
            }
            var latest = await this.Preview(package.Id, pipeline.Id);
            Assert.True(JsonElement.DeepEquals(latest.Aoi, oldAoi));
            Assert.Equal(near.Id, Assert.Single(latest.Workspaces).Id);
        }
        finally {
            release.Set();
            await blocked;
            if (pending is not null) { await pending; }
        }
    }

    [Fact]
    public async Task Query_validation_not_found_discarded_auth_and_openapi_are_explicit() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        var prefix = Bindings + "/preview?";
        var pair = $"packageId={package.Id}&pipelineId={pipeline.Id}";
        foreach (var query in new[] { "", $"pipelineId={pipeline.Id}", $"packageId={package.Id}",
            $"packageId=&pipelineId={pipeline.Id}", $"packageId=%20&pipelineId={pipeline.Id}",
            pair + "&packageId=" + package.Id, pair + "&PipelineId=" + pipeline.Id,
            $"packageId=%20{package.Id}&pipelineId={pipeline.Id}", $"packageId={package.Id}%20&pipelineId={pipeline.Id}",
            $"packageId=abc%09def&pipelineId={pipeline.Id}", $"packageId=abc%3A%3Adef&pipelineId={pipeline.Id}",
            $"packageId={new string('a', 201)}&pipelineId={pipeline.Id}",
            $"packageId={package.Id}&pipelineId=%20{pipeline.Id}", $"packageId={package.Id}&pipelineId=bad%3A%3Aid" }) {
            await this.AssertProblem(prefix + query, HttpStatusCode.BadRequest);
        }
        await this.AssertProblem(PreviewPath("missing-package", pipeline.Id), HttpStatusCode.NotFound, "Package not found.");
        await this.AssertProblem(PreviewPath(package.Id, "missing-pipeline"), HttpStatusCode.NotFound, "Pipeline not found.");
        using var discarded = await this.Client.PutAsJsonAsync($"/v1/packages/{package.Id}/discarded", new { operationId = Guid.NewGuid(), discarded = true, reason = "Test decision" });
        Assert.Equal(HttpStatusCode.OK, discarded.StatusCode);
        await this.AssertProblem(prefix + pair, HttpStatusCode.Conflict, "Reopen the Package before assigning a Workstream.");
        using var reopened = await this.Client.PutAsJsonAsync($"/v1/packages/{package.Id}/discarded", new { operationId = Guid.NewGuid(), discarded = false });
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Empty((await this.Preview(package.Id, pipeline.Id)).Workspaces);

        using var openApi = JsonDocument.Parse(await this.Client.GetStringAsync("/openapi/v1.json"));
        var paths = openApi.RootElement.GetProperty("paths");
        var operation = paths.GetProperty(Bindings + "/preview").GetProperty("get");
        var parameters = operation.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.Contains(parameters, item => item.GetProperty("name").GetString() == "packageId" && item.GetProperty("required").GetBoolean());
        Assert.Contains(parameters, item => item.GetProperty("name").GetString() == "pipelineId" && item.GetProperty("required").GetBoolean());
        foreach (var status in new[] { "200", "400", "401", "403", "404", "409", "500" }) {
            Assert.True(operation.GetProperty("responses").TryGetProperty(status, out _));
        }
        Assert.True(paths.GetProperty(Bindings + "/{id}").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(Bindings + "/{id}").TryGetProperty("delete", out _));
        Assert.True(paths.GetProperty(Bindings).TryGetProperty("post", out _));
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await this.Client.GetAsync(prefix + pair);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        this.User(@"PROD\unauthorized");
        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var forbidden = await this.Client.GetAsync(prefix + pair);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task Missing_aoi_reference_wrong_class_and_missing_row_fail_even_for_empty_pipeline() {
        await this.CategoryAsync();
        var empty = await this.PipelineAsync();
        var populated = await this.PipelineAsync();
        await this.WorkspaceAsync(populated.Id);
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var streams = this.App.Services.GetRequiredService<StreamNameMap>();
        foreach (var reference in new string?[] { null, "", $"point::{Guid.NewGuid():B}", $"surface::{Guid.NewGuid():B}" }) {
            var id = $"broken-{Guid.NewGuid():N}";
            await store.AppendEvents(streams.GetStreamName(new PackageId(id)), ExpectedStreamVersion.NoStream, [
                new NewStreamEvent(Guid.NewGuid(), new PackagesEvents.V1.PackageCreated(id, "test", "test.zip", "https://example.org/test.zip", reference!, null, null, DateTimeOffset.UtcNow), new()),
            ], default);
            foreach (var pipeline in new[] { empty, populated }) {
                await this.AssertProblem(PreviewPath(id, pipeline.Id), HttpStatusCode.InternalServerError, "Could not retrieve assignment preview.");
            }
        }
        var package = await this.PackageAsync();
        var state = await this.PackageStateAsync(package.Id);
        await this.DeleteSurfaceRow(Guid.Parse(state.GeometryRef!.Split("::")[1]));
        await this.AssertProblem(PreviewPath(package.Id, empty.Id), HttpStatusCode.InternalServerError, "Could not retrieve assignment preview.");
        await this.AssertProblem(PreviewPath(package.Id, populated.Id), HttpStatusCode.InternalServerError, "Could not retrieve assignment preview.");
    }

    [Fact]
    public async Task Missing_nonmatching_workspace_and_wrong_pipeline_coverage_fail_the_whole_preview() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var first = await this.PipelineAsync();
        var second = await this.PipelineAsync();
        var matching = await this.WorkspaceAsync(first.Id, Geometry, "Matching");
        var missing = await this.WorkspaceAsync(first.Id, DistantGeometry, "Nonmatching");
        var other = await this.WorkspaceAsync(second.Id, DistantGeometry, "Foreign");
        Assert.Equal(matching.Id, Assert.Single((await this.Preview(package.Id, first.Id)).Workspaces).Id);
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var stream = this.App.Services.GetRequiredService<StreamNameMap>().GetStreamName(new PipelineId(first.Id));
        await store.AppendEvents(stream, ExpectedStreamVersion.Any, [
            new NewStreamEvent(Guid.NewGuid(), new PipelineEvents.V1.WorkspaceAdded("Wrong scope", other.DisplayScale, $"surface::{other.Id}", DateTimeOffset.UtcNow), new()),
        ], default);
        await this.AssertProblem(PreviewPath(package.Id, first.Id), HttpStatusCode.InternalServerError, "Could not retrieve assignment preview.");
        Assert.Empty((await this.Preview(package.Id, second.Id)).Workspaces);

        var third = await this.PipelineAsync();
        await this.WorkspaceAsync(third.Id, Geometry, "Matching");
        var absent = await this.WorkspaceAsync(third.Id, DistantGeometry, "Absent nonmatch");
        await this.DeleteSurfaceRow(Guid.Parse(absent.Id));
        await this.AssertProblem(PreviewPath(package.Id, third.Id), HttpStatusCode.InternalServerError, "Could not retrieve assignment preview.");
        // Missing rows must also fail the Pipeline that has a separate scope error.
        await this.DeleteSurfaceRow(Guid.Parse(missing.Id));
        await this.AssertProblem(PreviewPath(package.Id, first.Id), HttpStatusCode.InternalServerError, "Could not retrieve assignment preview.");
    }

    [Fact]
    public async Task Invalid_owner_evidence_on_nonmatching_workspace_and_nonpolygon_native_shape_are_rejected() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        await this.WorkspaceAsync(pipeline.Id, Geometry, "Matching");
        var distant = await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Nonmatching");
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            var point = ArcGIS.Core.Geometry.MapPointBuilderEx.FromJson("""{"x":12,"y":55,"spatialReference":{"wkid":4326}}""");
            Assert.Throws<InvalidOperationException>(() => { _ = PackageRepository.RequireUsablePreviewPolygon(point); });
            using var database = new Geodatabase(new MobileGeodatabaseConnectionPath(new Uri(Path.Combine(this.App.DirectoryPath, "s100ed17.geodatabase"))));
            using var surface = database.OpenDataset<FeatureClass>("surface");
            using var definition = surface.GetDefinition();
            database.ApplyEdits(() => {
                using var cursor = surface.Search(new QueryFilter {
                    WhereClause = $"{definition.GetGlobalIDField()} = '{Guid.Parse(distant.Id).ToString("B").ToUpperInvariant()}'",
                }, false);
                Assert.True(cursor.MoveNext());
                using var row = cursor.Current;
                row["locked_by"] = "invalid";
                row.Store();
            });
            return true;
        });
        // Scope and owner validation share the existing read path. A corrupt
        // nonmatch cannot be silently ignored to publish a complete snapshot.
        await this.AssertProblem(PreviewPath(package.Id, pipeline.Id), HttpStatusCode.InternalServerError, "Could not retrieve assignment preview.");
    }

    [Fact]
    public async Task Cancellation_before_and_during_queued_native_work_does_not_affect_a_sibling_preview() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        var streams = this.App.Services.GetRequiredService<StreamNameMap>();
        var beforePackage = await this.EventIds(streams.GetStreamName(new PackageId(package.Id)));
        var beforePipeline = await this.EventIds(streams.GetStreamName(new PipelineId(pipeline.Id)));
        var beforeRows = await this.CountGeometryRows();
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkspaceService>();
        using var alreadyCancelled = new CancellationTokenSource();
        alreadyCancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetBindingPreviewAsync(package.Id, pipeline.Id, alreadyCancelled.Token));
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var cancellation = new CancellationTokenSource();
        var blocked = this.Runtime.Dispatcher.ExecuteAsync(() => {
            entered.Set();
            return release.Wait(TimeSpan.FromSeconds(10));
        });
        Task<BindingPreviewResponse>? canceled = null;
        Task<BindingPreviewResponse>? valid = null;
        try {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
            canceled = service.GetBindingPreviewAsync(package.Id, pipeline.Id, cancellation.Token);
            valid = service.GetBindingPreviewAsync(package.Id, pipeline.Id, default);
            Assert.False(valid.IsCompleted);
            cancellation.Cancel();
            // The dispatcher cannot interrupt an already running native callback.
            // Release it before awaiting the abandoned queued calculation.
            release.Set();
            Assert.True(await blocked);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled!);
            Assert.Equal(workspace.Id, Assert.Single((await valid).Workspaces).Id);
        }
        finally {
            cancellation.Cancel();
            release.Set();
            await blocked;
            if (canceled is not null) {
                try { await canceled; } catch (OperationCanceledException) { }
            }
            if (valid is not null) { await valid; }
        }
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var stream = this.App.Services.GetRequiredService<StreamNameMap>().GetStreamName(new BindingId($"{package.Id}::{pipeline.Id}"));
        Assert.False(await store.StreamExists(stream, default));
        Assert.False(this.App.Services.GetRequiredService<PipelineAssignmentIndex>().Contains(package.Id, pipeline.Id));
        Assert.Equal(beforePackage, await this.EventIds(streams.GetStreamName(new PackageId(package.Id))));
        Assert.Equal(beforePipeline, await this.EventIds(streams.GetStreamName(new PipelineId(pipeline.Id))));
        Assert.Equal(beforeRows, await this.CountGeometryRows());
        this.User(@"PROD\B100001");
        Assert.Null((await this.Client.GetFromJsonAsync<WorkspaceLockResponse>($"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/lock"))!.Owner);
    }

    private static string PreviewPath(string packageId, string pipelineId) =>
        $"{Bindings}/preview?packageId={Uri.EscapeDataString(packageId)}&pipelineId={Uri.EscapeDataString(pipelineId)}";

    private async Task<BindingPreviewResponse> Preview(string packageId, string pipelineId) {
        using var response = await this.Client.GetAsync(PreviewPath(packageId, pipelineId));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        var result = (await response.Content.ReadFromJsonAsync<BindingPreviewResponse>())!;
        Assert.Equal(packageId, result.PackageId);
        Assert.Equal(pipelineId, result.PipelineId);
        return result;
    }

    private async Task<JsonElement> Aoi(string packageId) =>
        (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"/v1/packages/{packageId}/geometry"))!.Aoi!.Value;

    private static void AssertPolygon(JsonElement geometry) {
        Assert.Equal(JsonValueKind.Object, geometry.ValueKind);
        Assert.True(geometry.TryGetProperty("rings", out _) || geometry.TryGetProperty("curveRings", out _));
        Assert.Equal(JsonValueKind.Object, geometry.GetProperty("spatialReference").ValueKind);
    }

    private async Task AssertProblem(string path, HttpStatusCode status, string? title = null) {
        using var response = await this.Client.GetAsync(path);
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)status, json.RootElement.GetProperty("status").GetInt32());
        if (title is not null) { Assert.Equal(title, json.RootElement.GetProperty("title").GetString()); }
        if (status == HttpStatusCode.InternalServerError) {
            Assert.False(json.RootElement.TryGetProperty("detail", out _));
            Assert.DoesNotContain("surface::", json.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".geodatabase", json.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task<Guid[]> EventIds(StreamName stream) {
        var store = this.App.Services.GetRequiredService<IEventStore>();
        var events = new List<Guid>();
        await foreach (var item in store.ReadEvents(stream, new StreamReadPosition(0), 100, default)) { events.Add(item.Id); }
        return events.ToArray();
    }

    private Task<long> CountGeometryRows() => this.Runtime.Dispatcher.ExecuteAsync(() => {
        using var database = new Geodatabase(new MobileGeodatabaseConnectionPath(new Uri(Path.Combine(this.App.DirectoryPath, "s100ed17.geodatabase"))));
        long count = 0;
        foreach (var definition in database.GetDefinitions<FeatureClassDefinition>()) {
            using (definition) {
                using var featureClass = database.OpenDataset<FeatureClass>(definition.GetName());
                count += featureClass.GetCount(new QueryFilter());
            }
        }
        return count;
    });

    private Task<bool> DeleteSurfaceRow(Guid id) => this.Runtime.Dispatcher.ExecuteAsync(() => {
        using var database = new Geodatabase(new MobileGeodatabaseConnectionPath(new Uri(Path.Combine(this.App.DirectoryPath, "s100ed17.geodatabase"))));
        using var surface = database.OpenDataset<FeatureClass>("surface");
        using var definition = surface.GetDefinition();
        database.ApplyEdits(() => {
            using var cursor = surface.Search(new QueryFilter {
                WhereClause = $"{definition.GetGlobalIDField()} = '{id.ToString("B").ToUpperInvariant()}'",
            }, false);
            Assert.True(cursor.MoveNext());
            using var row = cursor.Current;
            row.Delete();
        });
        return true;
    });
}
