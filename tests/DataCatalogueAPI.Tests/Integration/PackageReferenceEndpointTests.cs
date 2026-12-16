using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArcGIS.Core.Data;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Events;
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
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageReferenceEndpointTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    private const string Packages = "/v1/packages";
    private const string Source = "https://example.org/input.zip";
    private InMemoryEventStore Store => this.App.Services.GetRequiredService<InMemoryEventStore>();

    [Fact]
    public async Task OpenApi_documents_the_optional_create_field_and_ordinary_receipt() {
        using var document = JsonDocument.Parse(await this.Client.GetStringAsync("/openapi/v1.json"));
        var post = document.RootElement.GetProperty("paths").GetProperty(Packages).GetProperty("post");
        JsonElement Schema(JsonElement message) {
            var schema = message.GetProperty("content").GetProperty("application/json").GetProperty("schema");
            return schema.TryGetProperty("$ref", out var reference)
                ? document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1])
                : schema;
        }
        var request = Schema(post.GetProperty("requestBody"));
        if (request.TryGetProperty("required", out var required)) {
            Assert.DoesNotContain(required.EnumerateArray(), name => name.GetString() == "referencedPackageIds");
        }
        var ids = request.GetProperty("properties").GetProperty("referencedPackageIds");
        Assert.Equal(200, ids.GetProperty("maxItems").GetInt32());
        Assert.True(ids.GetProperty("uniqueItems").GetBoolean());
        Assert.Equal(200, ids.GetProperty("items").GetProperty("maxLength").GetInt32());
        var receipt = Schema(post.GetProperty("responses").GetProperty("201"));
        Assert.True(receipt.GetProperty("properties").TryGetProperty("referencedPackageIds", out _));
    }

    [Fact]
    public async Task Omitted_null_and_empty_lists_return_an_explicit_empty_array() {
        await this.CategoryAsync();
        foreach (var extra in new[] { "", ",\"referencedPackageIds\":null", ",\"referencedPackageIds\":[]" }) {
            var json = $$"""
                {"category":"test","absoluteUri":"{{Source}}","esriJSON":{{JsonSerializer.Serialize(Geometry)}}{{extra}}}
                """;
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await this.Client.PostAsync(Packages, content);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Empty(body.GetProperty("referencedPackageIds").EnumerateArray());
            Assert.Empty((await this.PackageStateAsync(body.GetProperty("id").GetString()!)).ReferencedPackageIds);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ordered_links_survive_both_append_paths_and_all_metadata_reads(bool automatic) {
        await this.CategoryAsync();
        var retained = await this.PackageAsync();
        using var discard = await this.Client.PutAsJsonAsync($"{Packages}/{retained.Id}/discarded",
            new { operationId = Guid.NewGuid(), discarded = true, reason = "Deferred" });
        discard.EnsureSuccessStatusCode();
        await this.CategoryAsync("other", "OT");
        var other = await this.PackageAsync(category: "other");
        var ids = new[] { other.Id, retained.Id }.OrderDescending(StringComparer.Ordinal).ToArray();
        var pipelines = automatic ? new[] { (await this.PipelineAsync()).Id, (await this.PipelineAsync()).Id } : Array.Empty<string>();
        await this.App.CreateAsync<CategoryResponse>("/v1/dispatcher/categories", new {
            id = "GeneralSubmission", displayName = "General", description = "Test fixtures", prefix = "GS",
            automaticPipelineIds = pipelines,
        });

        var before = this.Store.GetLastGlobalPosition();
        var created = await this.App.CreateAsync<PackageResponse>(Packages, new {
            category = "GeneralSubmission", absoluteUri = Source, esriJSON = Geometry,
            detailedGeometry = automatic ? new { aoi = Geometry, surfaces = Geometry } : null,
            metaData = new { refId = "external", title = "Source" }, severity = 9007199254740993UL,
            referencedPackageIds = ids, actor = "spoofed",
        });
        var path = $"{Packages}/{created.Id}";
        Assert.Equal(ids, created.ReferencedPackageIds);
        Assert.Equal(pipelines.Order(StringComparer.Ordinal), created.PipelineBindings.Select(item => item.PipelineId));
        var added = this.Store.ReadAll(before, 20).Select(item => item.Event.Payload).ToArray();
        Assert.Equal(automatic ? 5 : 2, added.Length);
        Assert.Equal(pipelines.Order(StringComparer.Ordinal), added.Take(pipelines.Length).Select(item => {
            var binding = Assert.IsType<DispatcherEvents.V1.Binded>(item);
            Assert.Equal(created.Id, binding.PackageId);
            return binding.PipelineId;
        }));
        var creation = Assert.IsType<PackageCreated>(added[pipelines.Length]);
        Assert.Equal(created.Id, creation.PackageId);
        Assert.Equal(@"PROD\alice", creation.Actor);
        Assert.Equal(ids, creation.ReferencedPackageIds);
        Assert.Equal(9007199254740993UL, Assert.IsType<SeverityUpdated>(added[pipelines.Length + 1]).Severity);
        if (automatic) { Assert.IsType<DetailedGeometryAdded>(added[^1]); }
        Assert.Equal(ids, (await this.PackageStateAsync(created.Id)).ReferencedPackageIds);
        foreach (var target in ids) { Assert.Empty((await this.PackageStateAsync(target)).ReferencedPackageIds); }

        await this.App.EventuallyAsync(async () => (await this.PackagesAsync()).Items.Any(item =>
            item.Id == created.Id && item.Severity == created.Severity));
        using var batch = await this.Client.PostAsJsonAsync(Packages + "/metadata/batch", new { packageIds = new[] { created.Id } });
        batch.EnsureSuccessStatusCode();
        var reads = this.App.Services.GetRequiredService<IDataCatalogueReadService>();
        var tools = new CatalogueReadTools(reads, new HttpContextAccessor(), NullLogger<CatalogueReadTools>.Instance);
        var mcpList = await tools.ListPackages(default);
        foreach (var item in new[] {
            (await this.Client.GetFromJsonAsync<PackageResponse>(path))!,
            (await this.PackagesAsync()).Items.Single(item => item.Id == created.Id),
            Assert.Single((await batch.Content.ReadFromJsonAsync<PackageMetadataBatchResponse>())!.Items),
            await tools.GetPackage(created.Id, default),
            mcpList.Items.Single(item => item.Id == created.Id),
        }) {
            Assert.Equal(ids, item.ReferencedPackageIds);
            Assert.Equal("external", item.MetaData!.RefId);
            Assert.Equal(9007199254740993UL, item.Severity);
        }
        var geometry = (await this.Client.GetFromJsonAsync<PackageGeometryResponse>(path + "/geometry"))!;
        Assert.True(geometry.Aoi.HasValue);
        Assert.Equal(automatic, geometry.DetailedGeometry?.Surfaces.HasValue == true);
        var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(path + "/history?contractVersion=5"))!;
        Assert.Equal(5, history.ContractVersion);
        Assert.Equal(added.Length, history.Items.Count);
        Assert.Single(history.Items, item => item.EventType == "packageCreated");
    }

    [Fact]
    public async Task A_reference_to_an_approved_target_leaves_its_job_and_membership_unchanged() {
        await this.CategoryAsync();
        var target = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = target.Id, pipelineId = pipeline.Id });
        var members = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        await this.App.EventuallyAsync(async () => (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(members))!.TotalCount == 1);
        var page = (await this.Client.GetFromJsonAsync<PagedResponse<WorkspacePackageResponse>>(members))!;
        var job = Assert.Single(page.Items).JobStatus;
        using var completed = await this.Client.PutAsJsonAsync($"{members}/{target.Id}/status",
            new { status = "noUpdate", expectedRevision = job.Revision });
        completed.EnsureSuccessStatusCode();
        var status = (await completed.Content.ReadFromJsonAsync<JobStatusMutationResponse>())!;
        using var review = await this.Client.PostAsJsonAsync($"{members}/{target.Id}/qc",
            new { action = "approve", expectedRevision = status.Revision });
        review.EnsureSuccessStatusCode();
        var approved = (await review.Content.ReadFromJsonAsync<JobStatusMutationResponse>())!;
        var source = await this.App.CreateAsync<PackageResponse>(Packages, new {
            category = "test", absoluteUri = Source, esriJSON = Geometry, referencedPackageIds = new[] { target.Id },
        });
        Assert.Empty(source.PipelineBindings);
        Assert.Equal(target.Id, Assert.Single(source.ReferencedPackageIds));
        var compact = await this.Client.GetFromJsonAsync<JsonElement>(members + "?includeAoi=false");
        var member = Assert.Single(compact.GetProperty("items").EnumerateArray());
        Assert.False(member.TryGetProperty("referencedPackageIds", out _));
        Assert.Equal(target.Id, member.GetProperty("packageId").GetString());
        Assert.Equal(approved.Revision, member.GetProperty("jobStatus").GetProperty("revision").GetString());
    }

    [Fact]
    public async Task Invalid_references_never_reserve_identity_write_geometry_or_append_package_or_binding_events() {
        await this.CategoryAsync();
        var target = await this.PackageAsync();
        var pipeline = await this.PipelineAsync();
        await this.App.CreateAsync<CategoryResponse>("/v1/dispatcher/categories", new {
            id = "source", displayName = "Source", description = "Test fixtures", prefix = "SR",
            automaticPipelineIds = new[] { pipeline.Id },
        });
        var before = this.Store.GetLastGlobalPosition();
        var rows = await this.CountRows();
        const string shortId = "SR-123-26";
        var values = new[] {
            "42", "\"alias\"", "[null]", "[\"\"]", "[\"  \"]", "[\" leading\"]", "[\"trailing \"]",
            """["a\u0000b"]""", """["a\ud800b"]""", """["a::b"]""",
            JsonSerializer.Serialize(new[] { target.Id, target.Id }),
            JsonSerializer.Serialize(new[] { target.MetaData!.ShortId }),
            JsonSerializer.Serialize(new[] { shortId }),
            JsonSerializer.Serialize(new[] { target.Id, "future" }),
            JsonSerializer.Serialize(new[] { new string('x', 201) }),
            JsonSerializer.Serialize(Enumerable.Range(0, 201).Select(index => $"id-{index}")),
        };
        foreach (var value in values) {
            var json = $$"""
                {"category":"source","absoluteUri":"{{Source}}","metaData":{"shortId":"{{shortId}}"},
                 "esriJSON":{{JsonSerializer.Serialize(Geometry)}},"referencedPackageIds":{{value}}}
                """;
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var failed = await this.Client.PostAsync(Packages, content);
            Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        }
        Assert.Equal(before, this.Store.GetLastGlobalPosition());
        Assert.Equal(rows, await this.CountRows());
        var retry = await this.PackageAsync(category: "source", metadata: new { shortId });
        Assert.Equal(shortId, retry.MetaData!.ShortId);
        Assert.Single(retry.PipelineBindings);
        Assert.Equal(rows + 1, await this.CountRows());
    }

    [Fact]
    public async Task Later_mutations_preserve_references_and_strict_patch_rejects_replacement() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var ids = new[] { (await this.PackageAsync(category: "GeneralSubmission")).Id };
        var created = await this.App.CreateAsync<PackageResponse>(Packages, new {
            category = "GeneralSubmission", absoluteUri = Source, esriJSON = Geometry,
            metaData = new { title = "Original" }, referencedPackageIds = ids,
        });
        var path = $"{Packages}/{created.Id}";
        var initial = (await this.Client.GetFromJsonAsync<PackageResponse>(path + "?includeEditContext=true&contractVersion=2"))!;
        Assert.Equal(ids, initial.ReferencedPackageIds);
        var expectedRevision = initial.EditContext!.EditRevision;
        var before = this.Store.GetLastGlobalPosition();
        var editable = (await this.Client.GetFromJsonAsync<PackageGeometryEditResponse>(path + "/geometry?includeEditContext=true"))!;
        using var invalidGeometry = await this.Client.PatchAsJsonAsync(path + "/geometry", new {
            expectedRevision = editable.GeometryEditContext!.EditRevision,
            detailedGeometry = new { points = new { mode = "replace", geometries = new[] { new { x = 12.5, y = 55.5, spatialReference = new { wkid = 4326 } } } } },
            referencedPackageIds = Array.Empty<string>(),
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidGeometry.StatusCode);
        foreach (var suffix in new[] { "", "?contractVersion=2" }) {
            using var rejected = await this.Client.PatchAsJsonAsync(path + suffix,
                new { expectedRevision, severity = 0, referencedPackageIds = Array.Empty<string>() });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        Assert.Equal(before, this.Store.GetLastGlobalPosition());
        using var edited = await this.Client.PatchAsJsonAsync(path + "?contractVersion=2", new {
            expectedRevision, severity = 0, metaData = new { title = "Updated" },
            descriptions = new[] { new { language = "en", text = "Updated" } },
        });
        edited.EnsureSuccessStatusCode();
        var receipt = (await edited.Content.ReadFromJsonAsync<PackageResponse>())!;
        Assert.NotEqual(expectedRevision, receipt.EditContext!.EditRevision);
        Assert.Equal(ids, receipt.ReferencedPackageIds);
        Assert.Equal("Updated", receipt.MetaData!.Title);
        Assert.Equal(0UL, receipt.Severity);
        Assert.Single(receipt.Descriptions!);
        using var replaced = await this.Client.PutAsJsonAsync(path + "/geometry",
            new { aoi = DistantGeometry, surfaces = DistantGeometry, referencedPackageIds = Array.Empty<string>() });
        replaced.EnsureSuccessStatusCode();
        Assert.Equal(ids, (await replaced.Content.ReadFromJsonAsync<PackageResponse>())!.ReferencedPackageIds);
        var pipeline = await this.PipelineAsync();
        var binding = await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = created.Id, pipelineId = pipeline.Id });
        using var removed = await this.Client.DeleteAsync($"/v1/dispatcher/bindings/{Uri.EscapeDataString(binding.Id)}");
        removed.EnsureSuccessStatusCode();
        foreach (var discarded in new[] { true, false }) {
            using var decision = await this.Client.PutAsJsonAsync(path + "/discarded",
                new { operationId = Guid.NewGuid(), discarded, reason = discarded ? "Deferred" : null });
            decision.EnsureSuccessStatusCode();
            Assert.Equal(ids, (await this.PackageStateAsync(created.Id)).ReferencedPackageIds);
        }
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync()).Items.SingleOrDefault(item =>
            item.Id == created.Id && item.MetaData?.Title == "Updated")?.ReferencedPackageIds.SequenceEqual(ids) == true);
    }

    [Theory]
    [InlineData("WorkZone", "WZ")]
    [InlineData("MarineAggregateExtraction", "MA")]
    [InlineData("ENC", "ENC")]
    [InlineData("Landdata", "LD")]
    [InlineData("CoastAndRock", "CR")]
    public async Task Archive_reconstruction_keeps_caller_ids_and_automatic_binding(string category, string prefix) {
        await this.CategoryAsync();
        var ids = new[] { (await this.PackageAsync()).Id, (await this.PackageAsync()).Id };
        var pipeline = await this.PipelineAsync();
        await this.App.CreateAsync<CategoryResponse>("/v1/dispatcher/categories", new {
            id = category, displayName = category, description = "Test fixtures", prefix,
            automaticPipelineIds = new[] { pipeline.Id },
        });
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");
        var file = category is "WorkZone" or "MarineAggregateExtraction"
            ? Directory.GetFiles(Path.Combine(samples, category), "*.zip").Order(StringComparer.Ordinal).First()
            : Path.Combine(samples, "ChartSubmissions", category, $"{prefix}-000-26.zip");
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(await File.ReadAllBytesAsync(file)), "File", Path.GetFileName(file));
        using var upload = await this.Client.PostAsync(Packages + "/repository", content);
        upload.EnsureSuccessStatusCode();
        var absoluteUri = (await upload.Content.ReadFromJsonAsync<FileResponse>())!.AbsoluteUri;
        var before = this.Store.GetLastGlobalPosition();
        var rows = await this.CountRows();
        using var unknown = await this.Client.PostAsJsonAsync(Packages, new {
            category, absoluteUri, importFromArchive = true, referencedPackageIds = new[] { "missing" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(before, this.Store.GetLastGlobalPosition());
        Assert.Equal(rows, await this.CountRows());

        var created = await this.App.CreateAsync<PackageResponse>(Packages, new {
            category, absoluteUri, importFromArchive = true, referencedPackageIds = ids,
        });
        Assert.Equal(ids, created.ReferencedPackageIds);
        Assert.Equal(absoluteUri, created.AbsoluteUri);
        Assert.Equal(pipeline.Id, Assert.Single(created.PipelineBindings).PipelineId);
        Assert.Equal(ids, (await this.PackageStateAsync(created.Id)).ReferencedPackageIds);
        var geometry = (await this.Client.GetFromJsonAsync<PackageGeometryResponse>($"{Packages}/{created.Id}/geometry"))!;
        Assert.True(geometry.Aoi.HasValue);
        Assert.NotNull(geometry.DetailedGeometry);
    }

    private Task<long> CountRows() => this.Runtime.Dispatcher.ExecuteAsync(() => {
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

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageReferenceReadTests(CatalogueFixture runtime)
{
    [Fact]
    public async Task Validation_reads_only_requested_streams_and_distinguishes_missing_failure_and_cancellation() {
        var store = new InMemoryEventStore();
        var probe = new PackageMetadataBatchEndpointTests.ReadProbe(store);
        await using var app = await CatalogueApplication.CreateAsync(runtime, configureServices: services =>
            services.AddSingleton<IEventStore>(probe));
        static StreamName Stream(string id) => new StreamNameMap().GetStreamName(new PackageId(id));
        foreach (var id in new[] { "A", "a", "missing-later", "corrupt" }) {
            var created = new PackageCreated(id == "corrupt" ? "another" : id, "test",
                "input.zip", "https://example.org/input.zip", "synthetic", null, null, DateTimeOffset.UtcNow) {
                ReferencedPackageIds = ["do-not-follow"],
            };
            await store.AppendEvents(Stream(id), ExpectedStreamVersion.NoStream,
                [new NewStreamEvent(Guid.NewGuid(), created, new())], default);
        }
        var before = store.GetLastGlobalPosition();
        using var scope = app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PackageCreationService>();
        static CreatePackageRequest Request(params string[] ids) => new() {
            Category = "test", AbsoluteUri = "https://example.org/input.zip",
            EsriJSON = CatalogueTest.Geometry, ReferencedPackageIds = ids,
        };
        foreach (var invalid in new[] { Request("A", "A"), Request("A", "\ud800"), Request("A", "a::b") }) {
            var rejected = await Assert.ThrowsAsync<PackageCreationException>(() => service.CreateAsync(invalid, default));
            Assert.Equal(PackageCreationError.Validation, rejected.Error);
        }
        Assert.Empty(probe.Exists);
        Assert.Empty(probe.Reads);
        var mutable = new[] { "A", "a", "missing-later", "never" };
        var snapshot = Request(mutable);
        mutable[0] = "changed";
        probe.BeforeRead = (stream, token) => stream.Equals(Stream("missing-later"))
            ? store.DeleteStream(stream, ExpectedStreamVersion.Any, token) : Task.CompletedTask;
        var absent = await Assert.ThrowsAsync<PackageCreationException>(() =>
            service.CreateAsync(snapshot, default));
        Assert.Equal(PackageCreationError.Validation, absent.Error);
        Assert.Equal(new[] { "A", "a", "missing-later" }.Select(Stream), probe.Reads.ToArray());
        Assert.Equal(probe.Reads.ToArray(), probe.Exists.ToArray());
        Assert.Equal(1, probe.PeakReads);

        probe.BeforeRead = (stream, _) => stream.Equals(Stream("a"))
            ? throw new InvalidDataException("private diagnostic") : Task.CompletedTask;
        foreach (var broken in new[] { "corrupt", "a" }) {
            probe.Reset();
            using var response = await app.Client.PostAsJsonAsync("/v1/packages", Request("A", broken, "never"));
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.DoesNotContain("private diagnostic", await response.Content.ReadAsStringAsync());
            Assert.Equal(new[] { "A", broken }.Select(Stream), probe.Reads.ToArray());
        }

        probe.Reset();
        using var source = new CancellationTokenSource();
        probe.BeforeRead = (_, token) => {
            Assert.Equal(source.Token, token);
            source.Cancel();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateAsync(Request("A", "a"), source.Token));
        Assert.Equal(Stream("A"), Assert.Single(probe.Reads));
        Assert.Equal(before, store.GetLastGlobalPosition());
    }
}