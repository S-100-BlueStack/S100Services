using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Initialization;
using DataCatalague.Api.PackageTypes;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalogue.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class InitializationAndSecurityTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    [Fact]
    public async Task Initialization_loads_file_workspaces_geometry_for_every_sample_and_half_assigned_packages() {
        var workspaceCounts = new Dictionary<string, int>();
        var workspaceFiles = new Dictionary<string, string> {
            ["ENC"] = "ENC.json",
            ["Paper Chart CARIS"] = "PaperChartCARIS.json",
            ["Paper Chart ESRI"] = "PaperChart.json",
        };
        foreach (var (name, file) in workspaceFiles) {
            using var definitions = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Samples", "Workspaces", file)));
            workspaceCounts.Add(name, definitions.RootElement.GetArrayLength());
        }
        await this.App.SeedAsync();
        var extractionCount = Math.Min(10, Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Samples", "MarineAggregateExtraction"), "*.zip").Length);
        var chartSampleCount = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Samples", "ChartSubmissions"), "*.zip", SearchOption.AllDirectories).Length;
        var expected = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Samples", "NoticesToMariners"), "*.json").Length + 2 + extractionCount + 5 + chartSampleCount;
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync()).TotalCount == expected);
        await this.App.EventuallyAsync(async () => {
            var page = (await this.Client.GetFromJsonAsync<PagedResponse<PipelineResponse>>("/v1/pipelines"))!;
            return page.TotalCount == 3 && page.Items.All(pipeline => pipeline.Workspaces.Count == workspaceCounts[pipeline.DisplayName]);
        });
        await this.App.EventuallyAsync(async () => (await this.Client.GetFromJsonAsync<PagedResponse<CategoryResponse>>("/v1/dispatcher/categories"))!.TotalCount == 7);
        var categories = (await this.Client.GetFromJsonAsync<PagedResponse<CategoryResponse>>("/v1/dispatcher/categories"))!;
        Assert.Equal(new[] { "CoastAndRock", "ENC", "GeneralSubmission", "Landdata", "MarineAggregateExtraction", "NoticeToMariners", "WorkZone" }, categories.Items.Select(item => item.Id).Order(StringComparer.Ordinal).ToArray());
        Assert.All(categories.Items, category => Assert.NotNull(category.Specification));
        var pipelines = (await this.Client.GetFromJsonAsync<PagedResponse<PipelineResponse>>("/v1/pipelines"))!;
        Assert.Equal(workspaceFiles.Keys.Order(StringComparer.Ordinal).ToArray(), pipelines.Items.Select(item => item.DisplayName).Order(StringComparer.Ordinal).ToArray());
        var workspacePolygons = new List<string>();
        foreach (var pipeline in pipelines.Items) {
            var filename = workspaceFiles[pipeline.DisplayName];
            using var definitions = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Samples", "Workspaces", filename)));
            Assert.Equal(definitions.RootElement.EnumerateArray().Select(area => area.GetProperty("displayName").GetString()).Order().ToArray(), pipeline.Workspaces.Select(workspace => workspace.DisplayName).Order().ToArray());
            foreach (var workspace in pipeline.Workspaces) {
                Assert.True(Guid.TryParse(workspace.Id, out _));
                Assert.Null(workspace.Owner);
                Assert.Null(workspace.LockedAtUtc);
                var detail = (await this.Client.GetFromJsonAsync<WorkspaceDetailResponse>($"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}"))!;
                workspacePolygons.Add(detail.EsriJSON);
            }
        }
        Assert.Equal(workspacePolygons.Count, workspacePolygons.Distinct().Count());
        var enc = pipelines.Items.Single(pipeline => pipeline.DisplayName == "ENC");
        Assert.All(new[] { "DK20109C", "DK20909C", "DK21733C", "DK21741C" }, name => Assert.DoesNotContain(enc.Workspaces, workspace => workspace.DisplayName == name));
        Assert.All(pipelines.Items.Where(pipeline => pipeline.Id != enc.Id), pipeline => Assert.Equal(9, pipeline.Workspaces.Count));
        Assert.Equal(expected / 2, (await this.PackagesAsync("?hasPipeline=true&pageSize=200")).TotalCount);
        Assert.Equal(expected - expected / 2, (await this.PackagesAsync("?hasPipeline=false&pageSize=200")).TotalCount);
        var categoryDefaults = categories.Items.ToDictionary(category => category.Id, category => category.AutomaticPipelineIds);
        var manualBindingCounts = pipelines.Items.ToDictionary(pipeline => pipeline.Id, _ => 0);
        var verifiedSampleHistoryKinds = new HashSet<bool>();
        var samplePackages = new List<PackageResponse>();
        for (var pageNumber = 1; samplePackages.Count < expected; pageNumber++) {
            var page = await this.PackagesAsync($"?pageSize=200&page={pageNumber}");
            Assert.NotEmpty(page.Items);
            samplePackages.AddRange(page.Items);
        }
        Assert.Equal(expected, samplePackages.Count);
        foreach (var package in samplePackages) {
            if (package.Category is "GeneralSubmission" or "MarineAggregateExtraction" or "WorkZone") {
                Assert.NotEmpty(package.Descriptions!);
                Assert.All(package.Descriptions!, description => Assert.Equal("en", description.Language));
            }
            var geometry = (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"/v1/packages/{package.Id}/geometry"))!;
            Assert.True(geometry.Aoi.HasValue, package.Id);
            Assert.NotEmpty(geometry.Aoi.Value.GetProperty("rings").EnumerateArray());
            var details = Assert.IsType<PackageDetailedGeometryResponse>(geometry.DetailedGeometry);
            Assert.True(details.Points.Count > 0 || details.Curves.HasValue || details.Surfaces.HasValue, package.Id);
            var source = await ReadSampleGeometry(package);
            await this.Runtime.Dispatcher.ExecuteAsync(() => {
                PackageGeometryAssertions.CalculatedCoverage(geometry, source);
                PackageGeometryAssertions.OrderedPoints(geometry, source);
                return true;
            });
            var bindings = (await this.Client.GetFromJsonAsync<BindingResponse[]>("/v1/dispatcher/bindings?packageId=" + package.Id))!;
            var defaults = categoryDefaults[package.Category!];
            if (bindings.Length > 0 && verifiedSampleHistoryKinds.Add(defaults.Count > 0)) {
                var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>($"/v1/packages/{package.Id}/history"))!;
                Assert.Contains(history.Items, item => item.EventType == "packageCreated");
                Assert.Contains(history.Items, item => item.EventType == "pipelineAssigned");
                Assert.All(history.Items, item => Assert.Equal("System", item.Actor));
            }
            if (defaults.Count > 0) {
                Assert.Equal(defaults, bindings.Select(binding => binding.PipelineId!).ToArray());
                Assert.StartsWith("database://", package.AbsoluteUri);
                Assert.EndsWith(".zip", package.FileName);
            }
            else {
                Assert.InRange(bindings.Length, 0, 1);
                foreach (var binding in bindings) { manualBindingCounts[binding.PipelineId!]++; }
            }
        }
        Assert.Equal(expected / 2 - chartSampleCount, manualBindingCounts.Values.Sum());
        Assert.InRange(manualBindingCounts.Values.Max() - manualBindingCounts.Values.Min(), 0, 1);
        Assert.Equal(2, (await this.PackagesAsync("?category=GeneralSubmission")).TotalCount);
        var workZones = await this.PackagesAsync("?category=WorkZone&pageSize=200");
        Assert.Equal(5, workZones.TotalCount);
        Assert.All(workZones.Items, package => {
            Assert.StartsWith("WZ-", package.MetaData!.ShortId);
            Assert.Equal("WorkZone", package.MetaData.Type);
            Assert.Equal("WorkZone", package.MetaData.Source);
            Assert.StartsWith("SAMPLE-2026-", package.MetaData.RefId);
            Assert.Contains("WorkZone case number:", Assert.Single(package.Descriptions!).Description);
            Assert.StartsWith("database://", package.AbsoluteUri);
            Assert.EndsWith(".zip", package.FileName);
        });
        var extractionPage = await this.PackagesAsync("?category=MarineAggregateExtraction&pageSize=200");
        Assert.Equal(extractionCount, extractionPage.TotalCount);
        foreach (var package in extractionPage.Items) {
            Assert.StartsWith("MA-", package.MetaData!.ShortId);
            Assert.True(Guid.TryParse(package.MetaData.RefId, out _));
            Assert.StartsWith("database://", package.AbsoluteUri);
            Assert.EndsWith(".zip", package.FileName);
            var geometry = (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"/v1/packages/{package.Id}/geometry"))!;
            Assert.True(geometry.DetailedGeometry!.Surfaces.HasValue);
        }
    }

    private async Task<PackageGeometry> ReadSampleGeometry(PackageResponse package) {
        var root = Path.Combine(AppContext.BaseDirectory, "Samples");
        if (package.Category is "NoticeToMariners" or "GeneralSubmission") {
            var reader = this.App.Services.GetRequiredService<SamplePackageReader>();
            var directory = package.Category == "NoticeToMariners" ? "NoticesToMariners" : "GeneralSubmission";
            var file = Path.Combine(root, directory, Uri.UnescapeDataString(package.FileName));
            var request = package.Category == "NoticeToMariners" ? await reader.ReadNoticeAsync(file, default) : await reader.ReadGeneralSubmissionAsync(file, default);
            Assert.Null(request.EsriJSON);
            Assert.True(request.CalculateSimplifiedAoiIfMissing);
            return Assert.IsType<PackageGeometry>(request.DetailedGeometry);
        }
        var path = package.Category is "MarineAggregateExtraction" or "WorkZone"
            ? Path.Combine(root, package.Category, package.FileName)
            : Path.Combine(root, "ChartSubmissions", package.Category!, package.FileName);
        await using var input = File.OpenRead(path);
        return package.Category switch {
            "MarineAggregateExtraction" => (await MarineAggregateArchive.ReadAsync(input, default)).Site.Geometry,
            "WorkZone" => (await WorkZoneArchive.ReadAsync(input, default)).Geometry,
            _ => (await ChartSubmissionArchive.ReadAsync(package.Category!, input, default)).Geometry,
        };
    }

    // Create data in one application and start a second application using the same native runtime.
    // Expected: The second application has a different database directory, no packages and no inherited category.
    [Fact]
    public async Task A_fresh_application_has_a_fresh_event_store_projections_and_database() {
        await this.CategoryAsync();
        await this.PackageAsync();
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync()).TotalCount == 1);
        await using var fresh = await CatalogueApplication.CreateAsync(this.Runtime);
        Assert.NotEqual(this.App.DirectoryPath, fresh.DirectoryPath);
        Assert.Equal(0, (await fresh.Client.GetFromJsonAsync<PagedResponse<PackageResponse>>("/v1/packages"))!.TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await fresh.Client.GetAsync("/v1/dispatcher/categories/test")).StatusCode);
        Assert.Single(Directory.GetFiles(fresh.DirectoryPath, "*.geodatabase"));
    }

    // Read each protected resource without a user, then as a user denied access membership.
    // Expected: Anonymous requests return 401; authenticated requests without access return 403.
    [Theory]
    [InlineData("/v1/packages")]
    [InlineData("/v1/pipelines")]
    [InlineData("/v1/workspaces")]
    [InlineData("/v1/dispatcher/categories")]
    public async Task Access_policy_requires_authentication_and_membership(string path) {
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        Assert.Equal(HttpStatusCode.Unauthorized, (await this.Client.GetAsync(path)).StatusCode);
        this.User("PROD\\outsider");
        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        Assert.Equal(HttpStatusCode.Forbidden, (await this.Client.GetAsync(path)).StatusCode);
    }

    // Create severity geometry, reject malformed geometry and inspect the generated OpenAPI document.
    // Expected: Creation returns 201 without exposing storage references; invalid input returns 400 and documented routes/statuses match the controllers.
    [Fact]
    public async Task Severity_creation_and_OpenAPI_describe_real_controller_actions() {
        using var created = await this.Client.PostAsJsonAsync("/v1/dispatcher/severity", new { severity = 1UL, esriJSON = Geometry });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var severity = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Empty(severity.RootElement.EnumerateObject());
        Assert.Equal(HttpStatusCode.BadRequest, (await this.Client.PostAsJsonAsync("/v1/dispatcher/severity", new { severity = 1UL, esriJSON = "invalid" })).StatusCode);
        using var document = JsonDocument.Parse(await this.Client.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/v1/packages").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/v1/packages/repository").GetProperty("post").GetProperty("responses").TryGetProperty("201", out _));
        var workspacePath = paths.GetProperty("/v1/pipelines/{id}/workspaces/{workspace}");
        Assert.False(workspacePath.TryGetProperty("post", out _));

        var lockPath = paths.GetProperty("/v1/pipelines/{id}/workspaces/{workspace}/lock");
        Assert.True(lockPath.TryGetProperty("get", out _));
        Assert.True(lockPath.TryGetProperty("post", out _));
        Assert.True(lockPath.TryGetProperty("delete", out _));

        Assert.True(paths.GetProperty("/v1/pipelines/{id}/workspaces/{workspace}/lock/profile").TryGetProperty("get", out _));
    }
}
