using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using DataCatalague.Api.Configuration;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Eventuous;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageGeometryEditNativeCorrectionTests(CatalogueFixture runtime, ITestOutputHelper output) : CatalogueTest(runtime)
{
    private const string Context = "?includeEditContext=true";
    private const string PointGeometry = """{"x":12.3412789,"y":55.2938127,"spatialReference":{"wkid":4326}}""";
    private const string Mixed = """
        ,"aoi":{"mode":"calculate"},"detailedGeometry":{
          "points":{"mode":"replace","geometries":[
            {"x":12.1412789,"y":55.1938127,"spatialReference":{"wkid":4326}},
            {"points":[[12.3014871,55.2918237],[12.3014871,55.2918237],[12.5031487,55.3927182]],"spatialReference":{"wkid":4326}},
            {"x":12.7614077,"y":55.3894342,"spatialReference":{"wkid":4326}}
          ]},
          "curves":{"mode":"replace","geometry":{
            "paths":[[[12.15,55.1],[12.23,55.23],[12.35,55.3]],[[12.66,55.61],[12.87,55.71]]],
            "spatialReference":{"wkid":4326}
          }},
          "surfaces":{"mode":"replace","geometry":{
            "rings":[
              [[12.2,55.2],[12.2,55.5],[12.5,55.5],[12.5,55.2],[12.2,55.2]],
              [[12.3,55.3],[12.4,55.3],[12.4,55.4],[12.3,55.4],[12.3,55.3]],
              [[12.6,55.65],[12.6,55.8],[12.8,55.8],[12.8,55.65],[12.6,55.65]]
            ],
            "spatialReference":{"wkid":4326}
          }}
        }
        """;
    private const string OutsidePoints = """
        ,"aoi":{"mode":"calculate"},"detailedGeometry":{
          "points":{"mode":"replace","geometries":[
            {"x":14.1237241,"y":56.7031749,"spatialReference":{"wkid":4326}}
          ]}
        }
        """;

    [Fact]
    public async Task Relative_mobile_geodatabase_and_point_readback_report_safe_diagnostics() {
        var captured = new ReadbackLogs();
        var workingDirectory = Directory.GetCurrentDirectory();
        var otherDirectory = Directory.CreateTempSubdirectory("geometry-edit-native-cwd-");
        try {
            Directory.SetCurrentDirectory(otherDirectory.FullName);
            await using var application = await CatalogueApplication.CreateAsync(this.Runtime, configureServices: services => {
                services.AddLogging(logging => logging.AddProvider(captured));
                services.AddSingleton<IOptions<PackagesOptions>>(provider => {
                    var configuration = provider.GetRequiredService<IConfiguration>();
                    var options = configuration.GetSection(PackagesOptions.SectionName).Get<PackagesOptions>()!;
                    var relative = Path.GetRelativePath(AppDomain.CurrentDomain.BaseDirectory, options.Geodatabase);
                    if (!Path.IsPathRooted(relative)) { Assert.False(File.Exists(relative)); }
                    return Options.Create(new PackagesOptions { Archive = options.Archive, Geodatabase = relative,
                        MaxFileSize = options.MaxFileSize, MaxExtractedSize = options.MaxExtractedSize });
                });
            });
            var path = await CreateGeometryPath(application);
            try {
                var operations = $$$""","detailedGeometry":{"points":{"mode":"replace","geometries":[{{{PointGeometry}}}]}}""";
                using var first = await Patch(application.Client, path, await Revision(application.Client, path), operations);
                Assert.Equal(HttpStatusCode.OK, first.StatusCode);
                var firstReceipt = await first.Content.ReadFromJsonAsync<PackageGeometryEditResponse>();
                var point = Assert.Single(firstReceipt!.DetailedGeometry!.Points);
                Assert.Equal(JsonValueKind.Object, point.GetProperty("spatialReference").ValueKind);
                var id = path.Split('/')[^2];
                var beforeRepeat = Capture(application, id);
                var rows = await this.CountRows(application);
                var reopened = await application.Client.GetFromJsonAsync<PackageGeometryEditResponse>(path + Context);
                var reopenedContext = reopened!.GeometryEditContext!;
                Assert.Equal(firstReceipt.GeometryEditContext!.EditRevision, reopenedContext.EditRevision);
                Assert.Equal(point.GetRawText(), Assert.Single(reopened.DetailedGeometry!.Points).GetRawText());
                Assert.Contains("replace", reopenedContext.Fields.Single(field => field.Field == "detailedGeometry.points").AllowedModes);
                using var repeated = await Patch(application.Client, path, reopenedContext.EditRevision!, operations);
                Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
                Assert.Equal(await first.Content.ReadAsStringAsync(), await repeated.Content.ReadAsStringAsync());
                var afterRepeat = Capture(application, id);
                Assert.Equal(beforeRepeat.Version, afterRepeat.Version);
                Assert.Equal(beforeRepeat.State.DetailedGeometry!.PointRefs.ToArray(), afterRepeat.State.DetailedGeometry!.PointRefs.ToArray());
                Assert.Equal(rows, await this.CountRows(application));

                const string distinct = ""","detailedGeometry":{"points":{"mode":"replace","geometries":[{"x":12.341281234,"y":55.293812765,"spatialReference":{"wkid":4326}}]}}""";
                using var changed = await Patch(application.Client, path, reopenedContext.EditRevision!, distinct);
                Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
                var afterChange = Capture(application, id);
                Assert.Equal(afterRepeat.Version + 1, afterChange.Version);
                var changedRef = Assert.Single(afterChange.State.DetailedGeometry!.PointRefs);
                Assert.NotEqual(Assert.Single(afterRepeat.State.DetailedGeometry!.PointRefs), changedRef);
                Assert.Equal(rows + 1, await this.CountRows(application));
                var changedReceipt = await changed.Content.ReadFromJsonAsync<PackageGeometryEditResponse>();
                Assert.NotEqual(point.GetRawText(), Assert.Single(changedReceipt!.DetailedGeometry!.Points).GetRawText());

                // Seed a meaningful legacy elevation in the isolated fixture.
                // The Editor must not discard it under the neutral placeholder rule.
                await this.SetFixturePointElevation(application, changedRef);
                var legacy = await application.Client.GetFromJsonAsync<PackageGeometryEditResponse>(path + Context);
                var legacyContext = legacy!.GeometryEditContext!;
                Assert.DoesNotContain("replace", legacyContext.Fields.Single(field => field.Field == "detailedGeometry.points").AllowedModes);
                using var refused = await Patch(application.Client, path, legacyContext.EditRevision!, operations);
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                Assert.Equal(afterChange.Version, Capture(application, id).Version);
            }
            finally {
                foreach (var diagnostic in captured.Messages) { output.WriteLine(diagnostic); }
            }
        }
        finally {
            Directory.SetCurrentDirectory(workingDirectory);
            otherDirectory.Delete();
        }
    }

    [Fact]
    public async Task Cancel_after_identical_aoi_stage_still_appends_a_clear_with_zero_new_rows() {
        var path = await CreateGeometryPath(this.App);
        var id = path.Split('/')[^2];
        const string points = """{"points":[[7.201823,55.201347],[7.810037,55.810021]],"spatialReference":{"wkid":4326}}""";
        using var seeded = await this.Client.PutAsJsonAsync(path, new { aoi = DistantGeometry, points });
        Assert.Equal(HttpStatusCode.OK, seeded.StatusCode);
        var aoi = JsonSerializer.Deserialize<JsonElement>(DistantGeometry);
        var editor = this.App.Services.GetRequiredService<PackageGeometryEditorService>();
        var replaced = await editor.EditAsync(id, new(await Revision(this.Client, path), new("replace", aoi), null), "editor", default);
        Assert.NotNull(replaced);
        var before = await this.PackageStateAsync(id);
        var rows = await this.CountRows();
        using var disconnected = new CancellationTokenSource();
        var mixed = new PackageGeometryEditRequest(replaced.GeometryEditContext!.EditRevision!,
            new("replace", aoi), new(new("clear"), null, null));
        var receipt = await editor.EditAsync(id, mixed, "editor", disconnected.Token, stage => {
            if (stage == GeometryEditStage.NativeCommitReturned) { disconnected.Cancel(); }
        });

        Assert.True(disconnected.IsCancellationRequested);
        Assert.NotNull(receipt);
        Assert.Null(receipt.DetailedGeometry);
        Assert.NotEqual(mixed.ExpectedRevision, receipt.GeometryEditContext!.EditRevision);
        var after = await this.PackageStateAsync(id);
        Assert.Equal(before.GeometryRef, after.GeometryRef);
        Assert.Empty(after.DetailedGeometry!.PointRefs);
        Assert.Equal(rows, await this.CountRows());
        using var history = await this.Client.GetFromJsonAsync<JsonDocument>($"/v1/packages/{id}/history?contractVersion=3");
        var change = history!.RootElement.GetProperty("items")[0].GetProperty("geometryChange").GetProperty("groups");
        Assert.Equal("detailedGeometry.points", Assert.Single(change.EnumerateArray()).GetProperty("field").GetString());
    }

    [Fact]
    public async Task Mixed_geometry_preserves_order_parts_holes_dimensions_and_calculated_coverage() {
        var path = await CreateGeometryPath(this.App);
        var id = path.Split('/')[^2];
        using var patch = await Patch(this.Client, path, await Revision(this.Client, path), Mixed);
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        var receipt = await patch.Content.ReadFromJsonAsync<PackageGeometryEditResponse>();
        Assert.NotNull(receipt);
        var written = await this.PackageStateAsync(id);
        var references = written.DetailedGeometry!;
        Assert.NotNull(references.CurveRef);
        Assert.NotNull(references.SurfaceRef);
        var repository = this.App.Services.GetRequiredService<PackageRepository>();
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            using var database = OpenDatabase(this.App);
            var (stored, _) = repository.ReadGeometryEdit(written, null, default);
            var pointGroup = stored.Groups[1];
            Assert.Equal(5, pointGroup.Summary.PositionCount);
            Assert.Equal(pointGroup.References.Length, receipt.DetailedGeometry!.Points.Count);
            var resultClasses = ReadClassMetadata(database);
            Assert.Equal(resultClasses["pointset"].Type == GeometryType.Point ? 5 : 3, pointGroup.Shapes.Length);
            var positions = pointGroup.Shapes.SelectMany(shape => shape.Shape switch {
                MapPoint point => (IEnumerable<MapPoint>)new[] { point },
                Multipoint points => points.Points,
                _ => throw new InvalidOperationException("Unexpected Point target shape."),
            }).ToArray();
            Assert.True(positions[0].X < positions[1].X && positions[1].X < positions[3].X && positions[3].X < positions[4].X);
            Assert.Equal(positions[1].X, positions[2].X);
            Assert.Equal(positions[1].Y, positions[2].Y);
            Assert.Equal(2, stored.Groups[2].Summary.PartCount);
            Assert.Equal(3, stored.Groups[3].Summary.PartCount);
            Assert.All(stored.Groups, group => {
                for (var index = 0; index < group.Shapes.Length; index++) {
                    var reference = group.References[index].Split("::", StringSplitOptions.None)[0];
                    var expected = resultClasses[reference];
                    var actual = group.Shapes[index].Shape;
                    Assert.Equal(expected.Type, actual.GeometryType);
                    Assert.Equal(expected.HasZ, actual.HasZ);
                    Assert.Equal(expected.HasM, actual.HasM);
                    Assert.False(actual.HasID);
                    Assert.True(actual.SpatialReference.IsEqual(expected.SpatialReference));
                    Assert.True(double.IsFinite(expected.SpatialReference.XYScale) && expected.SpatialReference.XYScale > 0);
                    var vertices = actual switch {
                        MapPoint point => (IEnumerable<MapPoint>)new[] { point },
                        Multipoint points => points.Points,
                        Multipart multipart => multipart.Points,
                        _ => throw new InvalidOperationException("Unexpected persisted geometry type."),
                    };
                    Assert.All(vertices, vertex => {
                        if (expected.HasZ) {
                            Assert.True(vertex.HasZ);
                            var zGrid = new GeometryStorageGrid(expected.SpatialReference.FalseZ, expected.SpatialReference.ZScale);
                            Assert.True(vertex.Z == 0d || zGrid.IsExpectedNode(0d, vertex.Z));
                        }
                        if (expected.HasM) { Assert.True(!vertex.HasM || double.IsNaN(vertex.M)); }
                    });
                }
            });
            AssertCoverage(stored);
            return true;
        });

        // Exercise replacement of the multi-feature and multipart sets as a no-op,
        // then clear an independent group without changing the saved coverage.
        using var repeated = await Patch(this.Client, path, receipt.GeometryEditContext!.EditRevision!, Mixed);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(await patch.Content.ReadAsStringAsync(), await repeated.Content.ReadAsStringAsync());
        using var cleared = await Patch(this.Client, path, receipt.GeometryEditContext.EditRevision!,
            ""","detailedGeometry":{"curves":{"mode":"clear"}}""");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var after = await this.PackageStateAsync(id);
        Assert.Equal(written.GeometryRef, after.GeometryRef);
        Assert.Equal(references.PointRefs.ToArray(), after.DetailedGeometry!.PointRefs.ToArray());
        Assert.Equal(references.SurfaceRef, after.DetailedGeometry.SurfaceRef);
        Assert.Null(after.DetailedGeometry.CurveRef);
    }

    [Fact]
    public async Task Collapsed_axis_calculation_contains_persisted_points_beyond_previous_aoi() {
        var path = await CreateGeometryPath(this.App);
        var id = path.Split('/')[^2];
        var before = await this.PackageStateAsync(id);
        using var patch = await Patch(this.Client, path, await Revision(this.Client, path), OutsidePoints);
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        var after = await this.PackageStateAsync(id);
        var repository = this.App.Services.GetRequiredService<PackageRepository>();
        await this.Runtime.Dispatcher.ExecuteAsync(() => {
            var (stored, original) = repository.ReadGeometryEdit(after, before, default);
            Assert.NotNull(original);
            var oldAoi = original.Groups[0].Shapes.Single().Shape;
            var newAoi = stored.Groups[0].Shapes.Single().Shape;
            var pointExtents = GetPointExtents(stored, newAoi.SpatialReference);
            // One persisted point collapses both axes in the AOI class reference.
            var pointExtent = Assert.Single(pointExtents);
            Assert.Equal(pointExtent.XMin, pointExtent.XMax);
            Assert.Equal(pointExtent.YMin, pointExtent.YMax);
            Assert.True(pointExtent.XMin > oldAoi.Extent.XMax);
            AssertCoverage(stored, oldAoi.Extent);
            return true;
        });
    }

    private static Envelope[] GetPointExtents(PackageRepository.EditGeometry stored, SpatialReference target) =>
        stored.Groups[1].Shapes.Select(point => GeometryEngine.Instance.Project(point.Shape, target).Extent).ToArray();

    private static void AssertCoverage(PackageRepository.EditGeometry stored, Envelope? fallback = null) {
        var aoi = stored.Groups[0].Shapes.Single().Shape;
        var actual = aoi.Extent;
        var extents = stored.Groups.Skip(1).SelectMany(group => group.Shapes)
            .Select(shape => GeometryEngine.Instance.Project(shape.Shape, aoi.SpatialReference).Extent).ToArray();
        var minX = extents.Min(extent => extent.XMin);
        var maxX = extents.Max(extent => extent.XMax);
        var minY = extents.Min(extent => extent.YMin);
        var maxY = extents.Max(extent => extent.YMax);
        if (minX == maxX) {
            Assert.NotNull(fallback);
            minX = Math.Min(minX, fallback.XMin);
            maxX = Math.Max(maxX, fallback.XMax);
        }
        if (minY == maxY) {
            Assert.NotNull(fallback);
            minY = Math.Min(minY, fallback.YMin);
            maxY = Math.Max(maxY, fallback.YMax);
        }
        Assert.Equal((minX, minY, maxX, maxY), (actual.XMin, actual.YMin, actual.XMax, actual.YMax));
    }

    private static Dictionary<string, (GeometryType Type, bool HasZ, bool HasM, SpatialReference SpatialReference, string Name)> ReadClassMetadata(Geodatabase database) {
        var result = new Dictionary<string, (GeometryType, bool, bool, SpatialReference, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in database.GetDefinitions<FeatureClassDefinition>()) {
            using (definition) {
                result[definition.GetName().Split('.')[^1]] =
                    (definition.GetShapeType(), definition.HasZ(), definition.HasM(), definition.GetSpatialReference(), definition.GetName());
            }
        }
        return result;
    }

    private static Geodatabase OpenDatabase(CatalogueApplication app) =>
        new(new MobileGeodatabaseConnectionPath(new Uri(Path.Combine(app.DirectoryPath, "s100ed17.geodatabase"))));

    private static PackageGeometryEditSnapshot Capture(CatalogueApplication app, string id) {
        var store = app.Services.GetRequiredService<InMemoryEventStore>();
        var streams = app.Services.GetRequiredService<StreamNameMap>();
        return PackageGeometryEditSnapshot.Read(store, streams.GetStreamName(new PackageId(id)), id, default)!;
    }

    private Task<bool> SetFixturePointElevation(CatalogueApplication app, string reference) =>
        this.Runtime.Dispatcher.ExecuteAsync(() => {
            var parts = reference.Split("::", StringSplitOptions.None);
            var id = Guid.Parse(parts[1]);
            using var database = OpenDatabase(app);
            using var table = database.OpenDataset<FeatureClass>(ReadClassMetadata(database)[parts[0]].Name);
            using var definition = table.GetDefinition();
            database.ApplyEdits(() => {
                using var cursor = table.Search(new QueryFilter {
                    WhereClause = $"{definition.GetGlobalIDField()} = '{id.ToString("B").ToUpperInvariant()}'",
                }, false);
                Assert.True(cursor.MoveNext());
                using var feature = Assert.IsAssignableFrom<Feature>(cursor.Current);
                var point = Assert.IsAssignableFrom<MapPoint>(feature.GetShape());
                var builder = new MapPointBuilderEx(point) { Z = 5d };
                feature.SetShape(builder.ToGeometry());
                feature.Store();
            });
            return true;
        });

    private Task<long> CountRows(CatalogueApplication? app = null) => this.Runtime.Dispatcher.ExecuteAsync(() => {
        using var database = OpenDatabase(app ?? this.App);
        long count = 0;
        foreach (var definition in database.GetDefinitions<FeatureClassDefinition>()) {
            using (definition) {
                using var featureClass = database.OpenDataset<FeatureClass>(definition.GetName());
                count += featureClass.GetCount(new QueryFilter());
            }
        }
        return count;
    });

    private static async Task<string> CreateGeometryPath(CatalogueApplication app) {
        await app.CreateAsync<CategoryResponse>("/v1/dispatcher/categories",
            new { id = "GeneralSubmission", displayName = "General Submission", description = "Test fixtures", prefix = "GS" });
        var package = await app.CreateAsync<PackageResponse>("/v1/packages",
            new { category = "GeneralSubmission", absoluteUri = "https://example.test/input.zip", esriJSON = Geometry });
        return $"/v1/packages/{package.Id}/geometry";
    }

    private static async Task<string> Revision(HttpClient client, string path) {
        using var response = await client.GetFromJsonAsync<JsonDocument>(path + Context);
        return response!.RootElement.GetProperty("geometryEditContext").GetProperty("editRevision").GetString()!;
    }

    private static async Task<HttpResponseMessage> Patch(HttpClient client, string path, string revision, string operations) {
        using var content = new StringContent($$"""{"expectedRevision":"{{revision}}"{{operations}}}""", Encoding.UTF8, "application/json");
        return await client.PatchAsync(path, content);
    }

    private sealed class ReadbackLogs : ILoggerProvider
    {
        internal ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new ReadbackLogger(this.Messages);

        public void Dispose() { }

        private sealed class ReadbackLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<T>(T state) where T : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<T>(LogLevel logLevel, EventId eventId, T state, Exception? exception, Func<T, Exception?, string> formatter) {
                if (eventId == PackageRepository.GeometryReadbackDiagnostic) { messages.Enqueue(formatter(state, null)); }
            }
        }
    }
}
