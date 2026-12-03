using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Events;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.PackageTypes;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Eventuous;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageCreationGeometryTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    private const string MultipartCoverage = """
        {"rings":[[[12,55],[12,56],[13,56],[13,55],[12,55]],[[12.4,55.4],[12.6,55.4],[12.6,55.6],[12.4,55.6],[12.4,55.4]],[[14,55],[14,56],[15,56],[15,55],[14,55]]],"spatialReference":{"wkid":4326}}
        """;
    private const string FirstIsland = """{"rings":[[[12.1,55.1],[12.1,55.3],[12.3,55.3],[12.3,55.1],[12.1,55.1]]],"spatialReference":{"wkid":4326}}""";
    private const string SecondIsland = """{"rings":[[[14.2,55.2],[14.2,55.4],[14.4,55.4],[14.4,55.2],[14.2,55.2]]],"spatialReference":{"wkid":4326}}""";
    private const string Gap = """{"rings":[[[13.2,55.2],[13.2,55.4],[13.8,55.4],[13.8,55.2],[13.2,55.2]]],"spatialReference":{"wkid":4326}}""";
    private const string Hole = """{"rings":[[[12.45,55.45],[12.45,55.55],[12.55,55.55],[12.55,55.45],[12.45,55.45]]],"spatialReference":{"wkid":4326}}""";
    private const string RepeatedPoints = """{"points":[[12.2,55.2],[12.3,55.3],[12.2,55.2]],"spatialReference":{"wkid":4326}}""";
    private const string Curves = """{"paths":[[[12.1,55.1],[12.3,55.3]],[[12.1,55.2],[12.3,55.2]]],"spatialReference":{"wkid":4326}}""";
    private const string Degenerate = """{"rings":[[[12,55],[12,56],[12,57],[12,55]]],"spatialReference":{"wkid":4326}}""";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Supplied_multipart_AOI_wins_with_details_and_drives_spatial_membership(bool? flag) {
        await this.CategoryAsync();
        var details = new PackageGeometry(DistantGeometry, RepeatedPoints, Curves, FirstIsland);
        var request = Request(MultipartCoverage, details, flag);
        var created = await this.App.CreateAsync<PackageResponse>("/v1/packages", request);
        var stored = await ReadGeometry(created.Id);
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            PackageGeometryAssertions.SuppliedCoverage(stored, MultipartCoverage);
            PackageGeometryAssertions.OrderedPoints(stored, details);
            Assert.Equal(2, stored.DetailedGeometry!.Curves!.Value.GetProperty("paths").GetArrayLength());
            var actualSurface = PolygonBuilderEx.FromJson(stored.DetailedGeometry.Surfaces!.Value.GetRawText());
            var expectedSurface = GeometryEngine.Instance.Project(PolygonBuilderEx.FromJson(FirstIsland), actualSurface.SpatialReference);
            Assert.True(GeometryEngine.Instance.Equals(expectedSurface, actualSurface));
            var actualCurve = PolylineBuilderEx.FromJson(stored.DetailedGeometry.Curves.Value.GetRawText());
            Assert.True(GeometryEngine.Instance.Equals(GeometryEngine.Instance.Project(PolylineBuilderEx.FromJson(Curves), actualCurve.SpatialReference), actualCurve));
            return true;
        });
        var pipeline = await this.PipelineAsync();
        var first = await this.WorkspaceAsync(pipeline.Id, FirstIsland, "First island");
        var second = await this.WorkspaceAsync(pipeline.Id, SecondIsland, "Second island");
        var gap = await this.WorkspaceAsync(pipeline.Id, Gap, "Gap");
        var hole = await this.WorkspaceAsync(pipeline.Id, Hole, "Hole");
        var binding = await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = created.Id, pipelineId = pipeline.Id });
        Assert.Equal(new[] { first.Id, second.Id }.Order().ToArray(), binding.Workspaces.Select(item => item.Id).Order().ToArray());
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync("?pipelineId=" + pipeline.Id)).TotalCount == 1);
        foreach (var (workspace, polygon, matches) in new[] { (first, FirstIsland, true), (second, SecondIsland, true), (gap, Gap, false), (hole, Hole, false) }) {
            var list = await this.PackagesAsync("?geometry=" + Uri.EscapeDataString(polygon));
            var members = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>($"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages"))!;
            if (matches) {
                Assert.Equal(created.Id, Assert.Single(list.Items).Id);
                Assert.Equal(created.Id, Assert.Single(members.Items).PackageId);
            }
            else {
                Assert.Empty(list.Items);
                Assert.Empty(members.Items);
            }
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AOI_only_creation_preserves_the_supplied_multipart_polygon(bool? flag) {
        await this.CategoryAsync();
        var package = await this.App.CreateAsync<PackageResponse>("/v1/packages", Request(MultipartCoverage, null, flag));
        var stored = await ReadGeometry(package.Id);
        Assert.Null(stored.DetailedGeometry);
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            PackageGeometryAssertions.SuppliedCoverage(stored, MultipartCoverage);
            return true;
        });
    }

    [Theory]
    [InlineData("point", false)]
    [InlineData("horizontal", false)]
    [InlineData("vertical", true)]
    [InlineData("mixed", true)]
    public async Task Opt_in_calculation_retains_legacy_envelope_and_collapsed_axis_fallback(string kind, bool explicitNull) {
        await this.CategoryAsync();
        // Use the real target reference so horizontal/vertical inputs exercise
        // truly collapsed axes even if the native surface class is projected.
        var probe = await this.PackageAsync();
        var probeGeometry = await ReadGeometry(probe.Id);
        var details = await this.Runtime.Dispatcher.ExecuteAsync(() => {
            var polygon = PolygonBuilderEx.FromJson(probeGeometry.Aoi!.Value.GetRawText());
            var extent = polygon.Extent;
            var sr = probeGeometry.Aoi.Value.GetProperty("spatialReference");
            var x = extent.XMin + extent.Width / 4;
            var y = extent.YMin + extent.Height / 4;
            var x2 = extent.XMax - extent.Width / 4;
            var y2 = extent.YMax - extent.Height / 4;
            string? points = kind == "point" ? JsonSerializer.Serialize(new { points = new[] { new[] { x, y } }, spatialReference = sr }) : null;
            string? curves = kind is "horizontal" or "vertical" ? JsonSerializer.Serialize(new {
                paths = new[] { new[] { new[] { x, y }, kind == "horizontal" ? new[] { x2, y } : new[] { x, y2 } } }, spatialReference = sr,
            }) : null;
            return kind == "mixed" ? new PackageGeometry(DistantGeometry, RepeatedPoints, Curves, FirstIsland)
                : new PackageGeometry(probeGeometry.Aoi.Value.GetRawText(), points, curves, null);
        });
        var request = Request(null, details, true);
        if (explicitNull) { request["esriJSON"] = null; }
        var created = await this.App.CreateAsync<PackageResponse>("/v1/packages", request);
        var stored = await ReadGeometry(created.Id);
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            PackageGeometryAssertions.CalculatedCoverage(stored, details);
            PackageGeometryAssertions.OrderedPoints(stored, details);
            return true;
        });
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("{invalid", true)]
    [InlineData(RepeatedPoints, true)]
    [InlineData("{\"rings\":[],\"spatialReference\":{\"wkid\":4326}}", true)]
    [InlineData("{\"rings\":[[[12,55],[12,56],[13,56],[12,55]]]}", true)]
    [InlineData("{\"curveRings\":[\"invalid native ring\"],\"spatialReference\":{\"wkid\":4326}}", true)]
    [InlineData(Degenerate, true)]
    [InlineData(Degenerate, false)]
    public async Task Invalid_supplied_AOI_never_falls_back_and_releases_identity(string invalid, bool flag) {
        await this.CategoryAsync();
        var rowsBefore = await CountGeometryRows();
        var request = Request(invalid, new PackageGeometry(Geometry, RepeatedPoints, null, null), flag);
        request["metaData"] = new JsonObject { ["shortId"] = "TT-333-26" };
        using var rejected = await this.Client.PostAsJsonAsync("/v1/packages", request);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Null(rejected.Headers.Location);
        Assert.Equal(rowsBefore, await CountGeometryRows());
        Assert.Empty((await this.PackagesAsync()).Items);
        request["esriJSON"] = MultipartCoverage;
        var retry = await this.App.CreateAsync<PackageResponse>("/v1/packages", request);
        Assert.Equal("TT-333-26", retry.MetaData!.ShortId);
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync()).Items.Any(item => item.Id == retry.Id));
        Assert.Equal(retry.Id, Assert.Single((await this.PackagesAsync()).Items).Id);
        Assert.True((await ReadGeometry(retry.Id)).Aoi.HasValue);
        using var scope = this.App.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IEventStore>();
        var stream = scope.ServiceProvider.GetRequiredService<StreamNameMap>().GetStreamName(new PackageId(retry.Id));
        var createdEvents = 0;
        await foreach (var item in store.ReadEvents(stream, new StreamReadPosition(0), 100, default)) {
            if (item.Payload is PackagesEvents.V1.PackageCreated) { createdEvents++; }
        }
        Assert.Equal(1, createdEvents);
    }

    [Theory]
    [InlineData(null, false, "none")]
    [InlineData(null, true, "none")]
    [InlineData(null, false, "valid")]
    [InlineData(null, true, "empty")]
    [InlineData(Geometry, true, "empty")]
    [InlineData(Geometry, false, "badPoints")]
    [InlineData(Geometry, true, "badSurfaces")]
    public async Task Missing_coverage_or_invalid_supplied_details_returns_400(string? aoi, bool flag, string kind) {
        await this.CategoryAsync();
        var detail = kind switch {
            "none" => null,
            "empty" => new PackageGeometry(Geometry, null, null, null),
            "badPoints" => new PackageGeometry(Geometry, "{\"points\":[],\"spatialReference\":{\"wkid\":4326}}", Curves, null),
            "badSurfaces" => new PackageGeometry(Geometry, RepeatedPoints, null, Degenerate),
            _ => new PackageGeometry(Geometry, RepeatedPoints, null, null),
        };
        var rowsBefore = await CountGeometryRows();
        using var rejected = await this.Client.PostAsJsonAsync("/v1/packages", Request(aoi, detail, flag));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Null(rejected.Headers.Location);
        Assert.Equal(rowsBefore, await CountGeometryRows());
        Assert.Empty((await this.PackagesAsync()).Items);
    }

    [Theory]
    [InlineData("ENC", "ENC", "ENC-000-26")]
    [InlineData("Landdata", "LD", "LD-000-26")]
    [InlineData("CoastAndRock", "CR", "CR-000-26")]
    public async Task Chart_archive_import_ignores_the_explicit_calculation_flag(string category, string prefix, string shortId) {
        await this.CategoryAsync(category, prefix);
        var path = Path.Combine(AppContext.BaseDirectory, "Samples", "ChartSubmissions", category, shortId + ".zip");
        var bytes = await File.ReadAllBytesAsync(path);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "File", Path.GetFileName(path));
        using var upload = await this.Client.PostAsync("/v1/packages/repository", form);
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        var resource = (await upload.Content.ReadFromJsonAsync<FileResponse>())!;
        var created = await this.App.CreateAsync<PackageResponse>("/v1/packages", new { category, absoluteUri = resource.AbsoluteUri, importFromArchive = true, calculateSimplifiedAoiIfMissing = true });
        Assert.Equal(shortId, created.MetaData!.ShortId);
        using var input = new MemoryStream(bytes);
        var source = (await ChartSubmissionArchive.ReadAsync(category, input, default)).Geometry;
        var stored = await ReadGeometry(created.Id);
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            PackageGeometryAssertions.CalculatedCoverage(stored, source);
            PackageGeometryAssertions.OrderedPoints(stored, source);
            return true;
        });
    }

    [Fact]
    public async Task Direct_service_validates_missing_AOI_and_OpenAPI_exposes_the_flag() {
        await this.CategoryAsync();
        using var scope = this.App.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PackageCreationService>();
        var request = new CreatePackageRequest { Category = "test", AbsoluteUri = "https://example.org/input.zip", DetailedGeometry = new(Geometry, RepeatedPoints, null, null) };
        var error = await Assert.ThrowsAsync<PackageCreationException>(() => service.CreateAsync(request, default));
        Assert.Equal(PackageCreationError.Validation, error.Error);
        using var document = JsonDocument.Parse(await this.Client.GetStringAsync("/openapi/v1.json"));
        Assert.Contains("calculateSimplifiedAoiIfMissing", document.RootElement.GetRawText());
    }

    private static JsonObject Request(string? aoi, PackageGeometry? details, bool? flag) {
        var request = new JsonObject { ["category"] = "test", ["absoluteUri"] = "https://example.org/input.zip" };
        if (aoi is not null) { request["esriJSON"] = aoi; }
        if (details is not null) { request["detailedGeometry"] = JsonSerializer.SerializeToNode(details, Web); }
        if (flag.HasValue) { request["calculateSimplifiedAoiIfMissing"] = flag.Value; }
        return request;
    }

    private async Task<PackageGeometryResponse> ReadGeometry(string id) => (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"/v1/packages/{id}/geometry"))!;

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
}
