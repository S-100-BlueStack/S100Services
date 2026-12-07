using ArcGIS.Core.Data;
using DataCatalague.Api.Models;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Eventuous;
using Microsoft.Extensions.DependencyInjection;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageGeometryEditEndpointTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    private const string Context = "?includeEditContext=true";
    private const string Original = Context + "&includeOriginal=true";
    private const string ClearPoints = ""","detailedGeometry":{"points":{"mode":"clear"}}""";
    private const string ReplacePoint = ""","detailedGeometry":{"points":{"mode":"replace","geometries":[{"x":12,"y":55,"spatialReference":{"wkid":4326}}]}}""";

    [Fact]
    public async Task Legacy_shape_shared_revision_and_original_availability_are_preserved() {
        var path = await this.GeneralSubmissionPath();
        using var ordinary = await this.Read(path + "/geometry");
        using var disabled = await this.Read(path + "/geometry?includeEditContext=FALSE");
        Assert.Equal(ordinary.RootElement.GetRawText(), disabled.RootElement.GetRawText());
        Assert.False(ordinary.RootElement.TryGetProperty("geometryEditContext", out _));
        using var editable = await this.Read(path + "/geometry" + Context);
        using var original = await this.Read(path + "/geometry" + Original);
        using var details = await this.Read(path + Context + "&contractVersion=2");
        var context = GeometryContext(editable);
        Assert.Equal(details.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString(),
            context.GetProperty("editRevision").GetString());
        Assert.False(context.TryGetProperty("originalGeometry", out _));
        var originalContext = GeometryContext(original);
        Assert.True(originalContext.GetProperty("originalAvailable").GetBoolean());
        Assert.Equal(ordinary.RootElement.GetRawText(), originalContext.GetProperty("originalGeometry").GetRawText());
        Assert.Empty(context.GetProperty("modifiedFields").EnumerateArray());
        var fields = context.GetProperty("fields").EnumerateArray().ToArray();
        Assert.Equal(new[] { "aoi", "detailedGeometry.points", "detailedGeometry.curves", "detailedGeometry.surfaces" },
            fields.Select(field => field.GetProperty("field").GetString()));
        Assert.False(fields[1].GetProperty("original").GetProperty("present").GetBoolean());

        foreach (var query in new[] {
            "?includeOriginal=false", "?includeEditContext=false&includeOriginal=true", "?includeEditContext=1",
            "?includeEditContext=", "?includeEditContext=true&IncludeEditContext=true",
            Context + "&includeOriginal=true&IncludeOriginal=false", Context + "&contractVersion=1",
        }) {
            using var invalid = await this.Client.GetAsync(path + "/geometry" + query);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.True(invalid.Headers.CacheControl?.NoStore == true);
        }
        using var openApi = await this.Read("/openapi/v1.json");
        var operations = openApi.RootElement.GetProperty("paths").GetProperty("/v1/packages/{id}/geometry");
        Assert.Contains(operations.GetProperty("get").GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "includeOriginal");
        Assert.True(operations.GetProperty("patch").GetProperty("responses").TryGetProperty("413", out _));
        Assert.True(operations.TryGetProperty("put", out _));
    }

    [Fact]
    public async Task Clear_is_reference_only_and_history_v3_reports_only_the_actual_change() {
        var path = await this.GeneralSubmissionPath();
        var id = path.Split('/')[^1];
        var geometry = path + "/geometry";
        var token = await this.Revision(geometry);

        // A public PUT preceding PATCH advances the same revision. Its old rows
        // remain available as Original, and its history item carries no new evidence.
        using var put = await this.Client.PutAsJsonAsync(geometry, new { aoi = Geometry, points = PointSet });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        using var stale = await this.Patch(geometry, token, ClearPoints);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("staleRevision", await Reason(stale));
        var before = await this.PackageStateAsync(id);
        var beforeRevision = await this.Revision(geometry);
        using var cleared = await this.Patch(geometry, beforeRevision, ClearPoints);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.True(cleared.Headers.CacheControl?.NoStore == true);
        var receipt = await cleared.Content.ReadFromJsonAsync<PackageGeometryEditResponse>();
        Assert.Null(receipt!.DetailedGeometry);
        var newRevision = receipt.GeometryEditContext!.EditRevision!;
        Assert.NotEqual(beforeRevision, newRevision);
        Assert.Equal(before.GeometryRef, (await this.PackageStateAsync(id)).GeometryRef);
        Assert.Null((await this.PackageStateAsync(id)).GeometryRequestHash);

        using var noop = await this.Patch(geometry, newRevision, ClearPoints);
        Assert.Equal(HttpStatusCode.OK, noop.StatusCode);
        Assert.Equal(await cleared.Content.ReadAsStringAsync(), await noop.Content.ReadAsStringAsync());

        using var v2 = await this.Read(path + "/history?contractVersion=2");
        using var v3 = await this.Read(path + "/history?contractVersion=3");
        Assert.Equal(3, v3.RootElement.GetProperty("contractVersion").GetInt32());
        var legacyAndNew = v3.RootElement.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("eventType").GetString() == "geometryReplaced").ToArray();
        Assert.Equal(2, legacyAndNew.Length);
        Assert.False(legacyAndNew[1].TryGetProperty("geometryChange", out _));
        Assert.Equal("PROD\\alice", legacyAndNew[0].GetProperty("actor").GetString());
        var updated = Assert.Single(legacyAndNew[0].GetProperty("geometryChange").GetProperty("groups").EnumerateArray());
        Assert.Equal("clear", updated.GetProperty("mode").GetString());
        Assert.Equal("detailedGeometry.points", updated.GetProperty("field").GetString());
        Assert.True(updated.GetProperty("before").GetProperty("present").GetBoolean());
        Assert.Equal(0, updated.GetProperty("after").GetProperty("featureCount").GetInt32());
        Assert.All(v2.RootElement.GetProperty("items").EnumerateArray(),
            item => Assert.False(item.TryGetProperty("geometryChange", out _)));

        using var legacyAfter = await this.Client.PutAsJsonAsync(geometry, new { aoi = Geometry, points = PointSet });
        Assert.Equal(HttpStatusCode.OK, legacyAfter.StatusCode);
        using var overwritten = await this.Read(geometry);
        Assert.NotEmpty(overwritten.RootElement.GetProperty("detailedGeometry").GetProperty("points").EnumerateArray());
    }

    [Fact]
    public async Task Unsupported_category_invalid_requests_and_security_are_explicit() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var path = $"/v1/packages/{package.Id}/geometry";
        var token = await this.Revision(path);
        using var protectedPackage = await this.Patch(path, token, ClearPoints);
        Assert.Equal(HttpStatusCode.Conflict, protectedPackage.StatusCode);
        Assert.Equal("unsupportedCategory", await Reason(protectedPackage));
        using var queried = await this.Patch(path + "?contractVersion=1", token, ClearPoints);
        Assert.Equal(HttpStatusCode.BadRequest, queried.StatusCode);
        Assert.Equal("invalidGeometryRequest", await Reason(queried));
        using var duplicate = await this.Patch(path, token, ""","aoi":{"mode":"calculate","mode":"calculate"}""");
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal("invalidGeometryRequest", await Reason(duplicate));
        using var large = await this.Patch(path, token, ClearPoints, 8_000_001);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        using var missing = await this.Patch("/v1/packages/missing/geometry", token, ClearPoints);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var type = await this.Client.PatchAsync(path, new StringContent("{}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, type.StatusCode);
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await this.Patch(path, token, ClearPoints);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        this.User("PROD\\unauthorized");
        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var forbidden = await this.Patch(path, token, ClearPoints);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task Stale_noop_and_reference_only_append_are_rejected_after_an_intervening_event() {
        var path = await this.GeneralSubmissionPath();
        var id = path.Split('/')[^1];
        var geometry = path + "/geometry";
        var token = await this.Revision(geometry);
        var editor = this.App.Services.GetRequiredService<PackageGeometryEditorService>();
        var staleNoop = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            editor.EditAsync(id, new(token, null, new(new("clear"), null, null)), "editor", default,
                stage => { if (stage == GeometryEditStage.BeforeNoOpCheck) { this.AppendSeverity(id, 17); } }));
        Assert.Equal("staleRevision", staleNoop.Reason);

        using var put = await this.Client.PutAsJsonAsync(geometry, new { aoi = Geometry, points = PointSet });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        token = await this.Revision(geometry);
        var before = await this.PackageStateAsync(id);
        var staleClear = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            editor.EditAsync(id, new(token, null, new(new("clear"), null, null)), "editor", default,
                stage => { if (stage == GeometryEditStage.BeforeAppend) { this.AppendSeverity(id, 19); } }));
        Assert.Equal("staleRevision", staleClear.Reason);
        var after = await this.PackageStateAsync(id);
        Assert.Equal((ulong?)19, after.Severity);
        Assert.Equal(before.GeometryRef, after.GeometryRef);
        Assert.Equal(before.DetailedGeometry!.PointRefs.ToArray(), after.DetailedGeometry!.PointRefs.ToArray());
    }

    [Fact]
    public async Task New_point_save_and_native_identical_replacement_return_exact_acknowledgements() {
        var path = await this.GeneralSubmissionPath();
        var id = path.Split('/')[^1];
        var geometry = path + "/geometry";
        var original = await this.PackageStateAsync(id);
        var token = await this.Revision(geometry);
        var originalRows = await this.CountGeometryRows();
        using var replaced = await this.Patch(geometry, token, ReplacePoint);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var receipt = await replaced.Content.ReadFromJsonAsync<PackageGeometryEditResponse>();
        Assert.Single(receipt!.DetailedGeometry!.Points);
        var written = await this.PackageStateAsync(id);
        Assert.Equal(original.GeometryRef, written.GeometryRef);
        Assert.Single(written.DetailedGeometry!.PointRefs);
        Assert.Equal(originalRows + 1, await this.CountGeometryRows());
        using var noop = await this.Patch(geometry, receipt.GeometryEditContext!.EditRevision!, ReplacePoint);
        Assert.Equal(HttpStatusCode.OK, noop.StatusCode);
        Assert.Equal(await replaced.Content.ReadAsStringAsync(), await noop.Content.ReadAsStringAsync());
        Assert.Equal(written.DetailedGeometry!.PointRefs.ToArray(), (await this.PackageStateAsync(id)).DetailedGeometry!.PointRefs.ToArray());
        Assert.Equal(originalRows + 1, await this.CountGeometryRows());
    }

    [Fact]
    public async Task Native_rollback_and_uncertain_commit_do_not_publish_partial_package_state() {
        var path = await this.GeneralSubmissionPath();
        var id = path.Split('/')[^1];
        var geometry = path + "/geometry";
        var token = await this.Revision(geometry);
        var editor = this.App.Services.GetRequiredService<PackageGeometryEditorService>();
        var point = JsonSerializer.Deserialize<JsonElement>("""{"x":12,"y":55,"spatialReference":{"wkid":4326}}""");
        var request = new PackageGeometryEditRequest(token, null, new(new("replace", Geometries: [point]), null, null));

        var originalRows = await this.CountGeometryRows();
        var rolledBack = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            editor.EditAsync(id, request, "editor", default, stage => {
                if (stage == GeometryEditStage.RowStaged) { throw new IOException("Synthetic staged-row failure."); }
            }));
        Assert.Equal("geometryPersistenceFailed", rolledBack.Reason);
        Assert.Equal(token, await this.Revision(geometry));
        Assert.Equal(originalRows, await this.CountGeometryRows());

        var uncertainNative = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            editor.EditAsync(id, request, "editor", default, stage => {
                if (stage == GeometryEditStage.NativeCommitReturned) { throw new IOException("Synthetic native outcome loss."); }
            }));
        Assert.Equal("geometryOutcomeUnknown", uncertainNative.Reason);
        Assert.Equal(originalRows + 1, await this.CountGeometryRows());
        Assert.Equal(token, await this.Revision(geometry));
        Assert.Null((await this.PackageStateAsync(id)).DetailedGeometry);

        var uncertainAppend = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            editor.EditAsync(id, request, "editor", default, stage => {
                if (stage == GeometryEditStage.AppendCommitted) { throw new IOException("Synthetic event outcome loss."); }
            }));
        Assert.Equal("geometryOutcomeUnknown", uncertainAppend.Reason);
        Assert.Equal(originalRows + 2, await this.CountGeometryRows());
        Assert.NotEqual(token, await this.Revision(geometry));
        Assert.Single((await this.PackageStateAsync(id)).DetailedGeometry!.PointRefs);
    }

    [Fact]
    public async Task Native_write_checks_head_before_rows_and_records_only_the_acknowledged_revision() {
        var path = await this.GeneralSubmissionPath();
        var id = path.Split('/')[^1];
        var geometry = path + "/geometry";
        var token = await this.Revision(geometry);
        var editor = this.App.Services.GetRequiredService<PackageGeometryEditorService>();
        var point = JsonSerializer.Deserialize<JsonElement>("""{"x":12,"y":55,"spatialReference":{"wkid":4326}}""");
        var request = new PackageGeometryEditRequest(token, null, new(new("replace", Geometries: [point]), null, null));
        var originalRows = await this.CountGeometryRows();

        var beforeWrite = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            editor.EditAsync(id, request, "editor", default, stage => {
                if (stage == GeometryEditStage.BeforeNativeWrite) { this.AppendSeverity(id, 17); }
            }));
        Assert.Equal("staleRevision", beforeWrite.Reason);
        Assert.Equal(originalRows, await this.CountGeometryRows());

        request = request with { ExpectedRevision = await this.Revision(geometry) };
        var beforeAppend = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            editor.EditAsync(id, request, "editor", default, stage => {
                if (stage == GeometryEditStage.BeforeAppend) { this.AppendSeverity(id, 18); }
            }));
        Assert.Equal("staleRevision", beforeAppend.Reason);
        Assert.Equal(originalRows + 1, await this.CountGeometryRows());
        Assert.Null((await this.PackageStateAsync(id)).DetailedGeometry);

        request = request with { ExpectedRevision = await this.Revision(geometry) };
        using var disconnected = new CancellationTokenSource();
        var receipt = await editor.EditAsync(id, request, "editor", disconnected.Token, stage => {
            if (stage == GeometryEditStage.NativeCommitReturned) { disconnected.Cancel(); }
            if (stage == GeometryEditStage.AppendCommitted) { this.AppendSeverity(id, 19); }
        });
        Assert.NotNull(receipt);
        Assert.Single(receipt.DetailedGeometry!.Points);
        Assert.NotEqual(receipt.GeometryEditContext!.EditRevision, await this.Revision(geometry));
        Assert.Equal((ulong?)19, (await this.PackageStateAsync(id)).Severity);
        Assert.Equal(originalRows + 2, await this.CountGeometryRows());
    }

    [Fact]
    public async Task Sparse_aoi_move_and_restore_use_only_current_coverage_in_each_workstream() {
        var path = await this.GeneralSubmissionPath();
        var id = path.Split('/')[^1];
        var geometry = path + "/geometry";
        var initial = await this.PackageStateAsync(id);
        var workspaces = new List<string>();
        var distant = new List<string>();
        foreach (var _ in Enumerable.Range(0, 2)) {
            var pipeline = await this.PipelineAsync();
            var near = await this.WorkspaceAsync(pipeline.Id, Geometry, "Near");
            var far = await this.WorkspaceAsync(pipeline.Id, DistantGeometry, "Far");
            await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = id, pipelineId = pipeline.Id });
            workspaces.Add($"/v1/pipelines/{pipeline.Id}/workspaces/{near.Id}/packages");
            distant.Add($"/v1/pipelines/{pipeline.Id}/workspaces/{far.Id}/packages");
        }
        await this.App.EventuallyAsync(() => Matches(workspaces, distant));
        var token = await this.Revision(geometry);
        using var move = await this.Patch(geometry, token, $$""","aoi":{"mode":"replace","geometry":{{DistantGeometry}}}""");
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        await this.App.EventuallyAsync(() => Matches(distant, workspaces));
        var moved = await this.PackageStateAsync(id);
        Assert.NotEqual(initial.GeometryRef, moved.GeometryRef);

        using var details = await this.Patch(geometry, await this.Revision(geometry), ReplacePoint);
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        Assert.Equal(moved.GeometryRef, (await this.PackageStateAsync(id)).GeometryRef);
        Assert.True(await Matches(distant, workspaces));

        using var restore = await this.Patch(geometry, await this.Revision(geometry), ""","aoi":{"mode":"restoreOriginal"}""");
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        await this.App.EventuallyAsync(() => Matches(workspaces, distant));
        Assert.Equal(initial.GeometryRef, (await this.PackageStateAsync(id)).GeometryRef);
        Assert.Single((await this.PackageStateAsync(id)).DetailedGeometry!.PointRefs);

        async Task<bool> Matches(IEnumerable<string> expected, IEnumerable<string> excluded) {
            foreach (var endpoint in expected) {
                var response = await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(endpoint);
                if (response?.TotalCount != 1 || response.Items.Single().PackageId != id) { return false; }
            }
            foreach (var endpoint in excluded) {
                if ((await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(endpoint))?.TotalCount != 0) { return false; }
            }
            return true;
        }
    }

    private Task<long> CountGeometryRows() => this.Runtime.Dispatcher.ExecuteAsync(() => {
        using var database = new Geodatabase(new MobileGeodatabaseConnectionPath(
            new Uri(Path.Combine(this.App.DirectoryPath, "s100ed17.geodatabase"))));
        long count = 0;
        foreach (var definition in database.GetDefinitions<FeatureClassDefinition>()) {
            using (definition) {
                using var featureClass = database.OpenDataset<FeatureClass>(definition.GetName());
                count += featureClass.GetCount(new QueryFilter());
            }
        }
        return count;
    });

    private const string PointSet = """{"points":[[12.25,55.25],[12.75,55.75]],"spatialReference":{"wkid":4326}}""";

    private async Task<string> GeneralSubmissionPath() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var package = await this.PackageAsync(category: "GeneralSubmission");
        return $"/v1/packages/{package.Id}";
    }

    private static JsonElement GeometryContext(JsonDocument response) => response.RootElement.GetProperty("geometryEditContext");

    private async Task<string> Revision(string geometry) {
        using var value = await this.Read(geometry + Context);
        return GeometryContext(value).GetProperty("editRevision").GetString()!;
    }

    private async Task<JsonDocument> Read(string path) {
        using var response = await this.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> Patch(string path, string revision, string operations, int padTo = 0) {
        var body = $$"""{"expectedRevision":"{{revision}}"{{operations}}}""".PadRight(padTo);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await this.Client.PatchAsync(path, content);
    }

    private static async Task<string?> Reason(HttpResponseMessage response) {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("reason").GetString();
    }

    private void AppendSeverity(string id, ulong severity) {
        var store = this.App.Services.GetRequiredService<InMemoryEventStore>();
        var stream = this.App.Services.GetRequiredService<StreamNameMap>().GetStreamName(new PackageId(id));
        var capture = PackageGeometryEditSnapshot.Read(store, stream, id, default)!;
        store.AppendPackageEdit(stream, new ExpectedStreamVersion(capture.Version), capture.Head,
            [new NewStreamEvent(Guid.NewGuid(), new SeverityUpdated(severity, DateTimeOffset.UtcNow, "concurrent-editor"), new())], default);
    }
}
