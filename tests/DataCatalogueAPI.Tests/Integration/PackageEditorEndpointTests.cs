using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Events;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.PackageTypes;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Eventuous;
using Microsoft.Extensions.DependencyInjection;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageEditorEndpointTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    [Fact]
    public async Task Edit_wire_preserves_uint64_original_metadata_and_assignments_and_search_projects_current_values() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        const string reference = "https://editor:credential@example.org/reference/source.zip?private=value#private-fragment";
        var package = await this.App.CreateAsync<PackageResponse>("/v1/packages", new {
            category = "GeneralSubmission", absoluteUri = reference,
            esriJSON = Geometry, metaData = new { title = "Oprindelig Århus", source = "Original portal", type = "Survey", refId = "Original ref" },
            severity = 9007199254740993UL,
        });
        Assert.Equal("source.zip", package.FileName);
        var createdState = await this.PackageStateAsync(package.Id);
        Assert.Equal("source.zip", createdState.FileName);
        Assert.Equal(reference, createdState.AbsoluteUri!.OriginalString);
        var pipeline = await this.PipelineAsync();
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        var path = $"/v1/packages/{package.Id}";
        using var baseline = await this.Client.GetAsync(path);
        using var baselineJson = JsonDocument.Parse(await baseline.Content.ReadAsStringAsync());
        Assert.False(baselineJson.RootElement.TryGetProperty("editContext", out _));
        using var duplicated = await this.Client.GetAsync(path + "?includeEditContext=false&includeEditContext=true");
        Assert.Equal(HttpStatusCode.BadRequest, duplicated.StatusCode);
        using var editRead = await this.Client.GetAsync(path + "?includeEditContext=true");
        Assert.True(editRead.Headers.CacheControl?.NoStore == true);
        using var editJson = JsonDocument.Parse(await editRead.Content.ReadAsStringAsync());
        var context = editJson.RootElement.GetProperty("editContext");
        var token = context.GetProperty("editRevision").GetString();
        Assert.Equal("metadataAndSeverity", context.GetProperty("comparisonScope").GetString());
        var original = context.GetProperty("original");
        Assert.Equal("9007199254740993", original.GetProperty("severity").GetRawText());
        Assert.Equal("/reference/source.zip", original.GetProperty("absoluteUri").GetString());
        Assert.Equal("source.zip", original.GetProperty("fileName").GetString());
        Assert.Equal("source.zip", editJson.RootElement.GetProperty("fileName").GetString());
        Assert.DoesNotContain("private=value", editJson.RootElement.GetRawText());
        Assert.DoesNotContain("private-fragment", editJson.RootElement.GetRawText());
        Assert.DoesNotContain("credential", editJson.RootElement.GetRawText());
        Assert.Equal("assigned", editJson.RootElement.GetProperty("assignmentStatus").GetString());

        const string editor = @"PROD\B222222";
        this.User(editor);
        using var saved = await this.Patch(path, $$"""
            {"expectedRevision":"{{token}}","metaData":{"title":"Rettet Århus","source":"Current portal","refId":null},"severity":18446744073709551615}
            """);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True(saved.Headers.CacheControl?.NoStore == true);
        using var committed = JsonDocument.Parse(await saved.Content.ReadAsStringAsync());
        var current = committed.RootElement;
        Assert.Equal("18446744073709551615", current.GetProperty("severity").GetRawText());
        Assert.Equal("Rettet Århus", current.GetProperty("metaData").GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, current.GetProperty("metaData").GetProperty("refId").ValueKind);
        Assert.Equal("Survey", current.GetProperty("metaData").GetProperty("type").GetString());
        Assert.Equal(pipeline.Id, Assert.Single(current.GetProperty("pipelineBindings").EnumerateArray()).GetProperty("pipelineId").GetString());
        Assert.Equal(original.GetRawText(), current.GetProperty("editContext").GetProperty("original").GetRawText());
        var committedRevision = current.GetProperty("editContext").GetProperty("editRevision").GetString();
        Assert.NotEqual(token, committedRevision);
        Assert.Equal(committedRevision, (await this.GetContext(path)).EditRevision);

        using var stale = await this.Patch(path, $$"""{"expectedRevision":"{{token}}","severity":18446744073709551615}""");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(path + "/history"))!;
        var edit = Assert.Single(history.Items, item => item.EventType == "metadataUpdated");
        var severity = Assert.Single(history.Items, item => item.EventType == "severityUpdated" && item.EditOperationId is not null);
        Assert.Equal(editor, edit.Actor);
        Assert.Equal(editor, severity.Actor);
        Assert.Equal(edit.EditOperationId, severity.EditOperationId);
        Assert.Equal(edit.OccurredAtUtc, severity.OccurredAtUtc);
        Assert.Equal(new PackageHistoryFieldChangeResponse("severity", true, "9007199254740993", "18446744073709551615"), Assert.Single(severity.Changes!));
        Assert.Contains(new PackageHistoryFieldChangeResponse("metaData.refId", true, "Original ref", null), edit.Changes!);
        Assert.Contains(history.Items, item => item.EventType == "pipelineAssigned" && item.PipelineId == pipeline.Id);

        await this.App.EventuallyAsync(async () => {
            var items = (await this.PackagesAsync("?q=Current%20portal")).Items;
            return items.SingleOrDefault()?.Id == package.Id;
        });
        Assert.Empty((await this.PackagesAsync("?q=Original%20portal")).Items);
        Assert.Equal(package.Id, Assert.Single((await this.PackagesAsync("?q=Rettet%20%C3%85rhus")).Items).Id);
        Assert.Null(Assert.Single((await this.PackagesAsync("?q=Current%20portal")).Items).EditContext);
    }

    [Theory]
    [InlineData("https://editor:credential@example.org/reference/source.zip?private=value#private-fragment", "source.zip", "/reference/source.zip")]
    [InlineData("https://example.org/reference/source.zip?redirect=/private-query#private-fragment", "source.zip", "/reference/source.zip")]
    [InlineData("database://editor:credential@b538a105-cb34-490c-9d2b-3603f1a7837b?private=value#private-fragment",
        "b538a105-cb34-490c-9d2b-3603f1a7837b", "database://b538a105-cb34-490c-9d2b-3603f1a7837b")]
    public async Task Retained_legacy_filenames_are_redacted_across_read_projections_without_changing_events(
        string reference, string expectedFileName, string expectedSource) {
        const string packageId = "legacy-source";
        var store = this.App.Services.GetRequiredService<InMemoryEventStore>();
        var streams = this.App.Services.GetRequiredService<StreamNameMap>();
        var stream = streams.GetStreamName(new PackageId(packageId));
        var legacyFileName = Path.GetFileName(reference);
        var utc = DateTimeOffset.UtcNow;
        await store.AppendEvents(stream, ExpectedStreamVersion.NoStream, [
            new NewStreamEvent(Guid.NewGuid(), new PackagesEvents.V1.PackageCreated(
                packageId, "GeneralSubmission", legacyFileName, reference, "synthetic-aoi", null, null, utc), new()),
            new NewStreamEvent(Guid.NewGuid(), new PackagesEvents.V1.SeverityUpdated(7, utc), new()),
        ], default);

        var path = $"/v1/packages/{packageId}";
        var ordinary = await this.Client.GetFromJsonAsync<PackageResponse>(path);
        var optedIn = await this.Client.GetFromJsonAsync<PackageResponse>(path + "?includeEditContext=true");
        AssertSource(Assert.IsType<PackageResponse>(ordinary));
        AssertSource(Assert.IsType<PackageResponse>(optedIn));
        Assert.Equal(expectedFileName, optedIn!.EditContext!.Original!.FileName);
        Assert.Equal(expectedSource, optedIn.EditContext.Original.AbsoluteUri);

        await this.App.EventuallyAsync(async () => (await this.PackagesAsync()).Items.Any(item => item.Id == packageId));
        AssertSource(Assert.Single((await this.PackagesAsync()).Items, item => item.Id == packageId));
        var reads = this.App.Services.GetRequiredService<IDataCatalogueReadService>();
        AssertSource(await reads.GetPackageAsync(packageId, default));
        var list = await reads.GetPackagesAsync(null, null, 1, 20, null, null, default);
        AssertSource(Assert.Single(list.Items, item => item.Id == packageId));

        using var edit = await this.Patch(path, $$"""
            {"expectedRevision":"{{optedIn.EditContext.EditRevision}}","metaData":{"title":"Edited legacy metadata"} }
            """);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var current = Assert.IsType<PackageResponse>(await edit.Content.ReadFromJsonAsync<PackageResponse>());
        AssertSource(current);
        Assert.Equal(optedIn.EditContext.Original, current.EditContext!.Original);

        var state = await this.PackageStateAsync(packageId);
        Assert.Equal(legacyFileName, state.FileName);
        Assert.Equal(reference, state.AbsoluteUri!.OriginalString);
        var originalEvent = Assert.IsType<PackagesEvents.V1.PackageCreated>(store.ReadPackageStream(stream, default)![0].Payload);
        Assert.Equal(legacyFileName, originalEvent.FileName);
        Assert.Equal(reference, originalEvent.AbsoluteUri);

        void AssertSource(PackageResponse response) {
            Assert.Equal(expectedFileName, response.FileName);
            Assert.Equal(expectedSource, response.AbsoluteUri);
        }
    }

    [Fact]
    public async Task Bad_requests_and_unauthorized_writes_preserve_event_count_and_revision() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var package = await this.PackageAsync(category: "GeneralSubmission");
        var path = $"/v1/packages/{package.Id}";
        var token = (await this.GetContext(path)).EditRevision;
        foreach (var invalid in new[] {
            """{"severity":0}""", """{"expectedRevision":"invalid","severity":0}""", $$"""{"expectedRevision":"{{token}}","metaData":{} }""",
            $$"""{"expectedRevision":"{{token}}","severity":0,"SEVERITY":1}""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"title":"good","t\u0069tle":"duplicate"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"title":"good","Title":"duplicate"} }""",
            $$"""{"expectedRevision":"{{token}}","expectedRevision":"{{token}}","severity":0}""",
            $$"""{"expectedRevision":"{{token}}","actor":"fake","severity":0}""",
            $$"""{"expectedRevision":"{{token}}","id":"fake","severity":0}""",
            $$"""{"expectedRevision":"{{token}}","category":"fake","severity":0}""",
            $$"""{"expectedRevision":"{{token}}","absoluteUri":"fake","severity":0}""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"shortId":"fake"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"createdUTC":"fake"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"title":{"text":"nested"} } }""",
            $$"""{"expectedRevision":"{{token}}","metaData":null,"severity":0}""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"title":"  "} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"title":"control\u0000"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"title":"invalid\uD800"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"title":"{{new string('x', 513)}}"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"type":"{{new string('x', 129)}}"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"refId":"{{new string('x', 257)}}"} }""",
            $$"""{"expectedRevision":"{{token}}","metaData":{"source":"{{new string('x', 513)}}"} }""",
        }.Concat(new[] { "-0", "-1", "1.0", "1e0", "18446744073709551616", "null", "\"1\"", "true", "01" }
            .Select(number => $$"""{"expectedRevision":"{{token}}","severity":{{number}} }"""))) {
            using var rejection = await this.Patch(path, invalid);
            Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
            Assert.DoesNotContain("fake", await rejection.Content.ReadAsStringAsync());
        }
        var valid = $$"""{"expectedRevision":"{{token}}","severity":0}""";
        using var tooLarge = await this.Patch(path, valid.PadRight(16385));
        Assert.Equal(HttpStatusCode.BadRequest, tooLarge.StatusCode);
        using var invalidUtf8 = new ByteArrayContent([0xff, 0xfe, 0x7b, 0x7d]);
        invalidUtf8.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var encodingError = await this.Client.PatchAsync(path, invalidUtf8);
        Assert.Equal(HttpStatusCode.BadRequest, encodingError.StatusCode);
        using var notFound = await this.Patch("/v1/packages/missing", valid);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var forbidden = await this.Patch(path, valid);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        this.Client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await this.Patch(path, valid);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        this.User(@"PROD\reader");
        Assert.Equal(token, (await this.GetContext(path)).EditRevision);
        var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(path + "/history"))!;
        Assert.Equal(2, history.Items.Count);
        Assert.Empty((await this.GetContext(path)).ModifiedFields!);

        using var boundary = await this.Patch(path, valid.PadRight(16384));
        Assert.Equal(HttpStatusCode.OK, boundary.StatusCode);
        var response = (await boundary.Content.ReadFromJsonAsync<PackageResponse>())!;
        Assert.Equal(0UL, response.Severity);
    }

    [Fact]
    public async Task Two_writers_with_one_revision_can_commit_only_one_combined_edit() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var package = await this.PackageAsync(category: "GeneralSubmission");
        var path = $"/v1/packages/{package.Id}";
        var token = (await this.GetContext(path)).EditRevision;
        var responses = await Task.WhenAll(
            this.Patch(path, $$"""{"expectedRevision":"{{token}}","severity":0,"metaData":{"title":"First"} }"""),
            this.Patch(path, $$"""{"expectedRevision":"{{token}}","severity":1,"metaData":{"title":"Second"} }"""));
        using var accepted = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        using var conflict = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var committed = (await accepted.Content.ReadFromJsonAsync<PackageResponse>())!;
        Assert.Equal(committed.MetaData!.Title == "First" ? 0UL : 1UL, committed.Severity);
        var history = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>(path + "/history"))!;
        var operation = Assert.Single(history.Items, item => item.EventType == "metadataUpdated").EditOperationId;
        Assert.NotNull(operation);
        Assert.Equal(2, history.Items.Count(item => item.EditOperationId == operation));
        Assert.Equal(4, history.Items.Count);
        Assert.Equal(committed.EditContext!.EditRevision, (await this.GetContext(path)).EditRevision);
    }

    [Fact]
    public async Task Editing_imported_workzone_preserves_original_zip_bytes_and_workspace_membership() {
        await this.CategoryAsync("WorkZone", "WZ");
        var bytes = WorkZoneZip();
        const string name = "Synthetic WorkZone %23.zip";
        using var upload = new MultipartFormDataContent();
        upload.Add(new ByteArrayContent(bytes), "File", name);
        using var stored = await this.Client.PostAsync("/v1/packages/repository", upload);
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        var source = (await stored.Content.ReadFromJsonAsync<FileResponse>())!;
        var created = await this.App.CreateAsync<PackageResponse>("/v1/packages", new {
            category = "WorkZone", absoluteUri = source.AbsoluteUri, importFromArchive = true, severity = 0UL,
        });
        Assert.Equal(name, created.FileName);
        var pipeline = await this.PipelineAsync();
        var workspace = await this.WorkspaceAsync(pipeline.Id);
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = created.Id, pipelineId = pipeline.Id });
        var path = $"/v1/packages/{created.Id}";
        var memberships = $"/v1/pipelines/{pipeline.Id}/workspaces/{workspace.Id}/packages";
        await this.App.EventuallyAsync(async () => await ReadMembership() == created.Id);
        var state = await this.PackageStateAsync(created.Id);
        var original = await this.GetContext(path);
        Assert.Equal("Oprindelig havnesag", original.Original!.MetaData.Title);
        Assert.Equal(name, original.Original.FileName);
        Assert.Equal(source.AbsoluteUri, original.Original.AbsoluteUri);
        var resources = this.App.Services.GetRequiredService<DispatcherResourceService>();
        var archiveId = Guid.Parse(new Uri(source.AbsoluteUri!).Host);
        var before = await resources.ReadArchiveAsync(archiveId, WorkZoneArchive.MaximumArchiveBytes, default);
        Assert.NotNull(before);
        Assert.Equal(bytes, before.Value.Data);

        using var edit = await this.Patch(path, $$"""
            {"expectedRevision":"{{original.EditRevision}}","metaData":{"title":"Lokal havnesag"},"severity":18446744073709551614}
            """);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var current = (await edit.Content.ReadFromJsonAsync<PackageResponse>())!;
        Assert.Equal(source.AbsoluteUri, current.AbsoluteUri);
        Assert.Equal(name, current.FileName);
        Assert.Equal("Lokal havnesag", current.MetaData!.Title);
        Assert.Equal("WorkZone", current.MetaData.Type);
        Assert.Equal("WorkZone", current.MetaData.Source);
        Assert.Equal("SAMPLE-2026-001", current.MetaData.RefId);
        Assert.Equal(created.MetaData!.ShortId, current.MetaData.ShortId);
        Assert.Equal(created.Descriptions, current.Descriptions);
        Assert.Equal(original.Original, current.EditContext!.Original);
        var readback = await this.PackageStateAsync(created.Id);
        Assert.Equal(state.GeometryRef, readback.GeometryRef);
        Assert.Equal(state.DetailedGeometry!.SurfaceRef, readback.DetailedGeometry!.SurfaceRef);
        Assert.Equal(state.AbsoluteUri, readback.AbsoluteUri);
        var after = await resources.ReadArchiveAsync(archiveId, WorkZoneArchive.MaximumArchiveBytes, default);
        Assert.NotNull(after);
        Assert.Equal(name, before.Value.FileName);
        Assert.Equal(name, after.Value.FileName);
        Assert.Equal(SHA256.HashData(before.Value.Data), SHA256.HashData(after.Value.Data));
        Assert.Equal(bytes, after.Value.Data);
        Assert.Equal(pipeline.Id, Assert.Single(current.PipelineBindings).PipelineId);
        Assert.Equal(created.Id, await ReadMembership());

        async Task<string?> ReadMembership() {
            using var response = await this.Client.GetAsync(memberships);
            if (response.StatusCode == HttpStatusCode.NotFound) { return null; }
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<PagedResponse<WorkspacePackageResponse>>();
            return page?.Items.SingleOrDefault()?.PackageId;
        }
    }

    [Fact]
    public async Task Read_only_category_is_explicit_and_openapi_describes_get_and_patch() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        var path = $"/v1/packages/{package.Id}";
        var context = await this.GetContext(path);
        Assert.Empty(context.EditableFields);
        Assert.Equal("unsupportedCategory", context.ReadOnlyReason);
        Assert.Empty(context.ModifiedFields!);
        using var result = await this.Patch(path, $$"""{"expectedRevision":"{{context.EditRevision}}","severity":0}""");
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);

        using var response = await this.Client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var route = doc.RootElement.GetProperty("paths").GetProperty("/v1/packages/{id}");
        Assert.Contains(route.GetProperty("get").GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "includeEditContext");
        var patch = route.GetProperty("patch");
        Assert.True(patch.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/json", out _));
        Assert.True(patch.GetProperty("responses").TryGetProperty("409", out _));
    }

    private async Task<HttpResponseMessage> Patch(string path, string json) {
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        return await this.Client.PatchAsync(path, body);
    }

    private async Task<PackageEditContextResponse> GetContext(string path) =>
        (await this.Client.GetFromJsonAsync<PackageResponse>(path + "?includeEditContext=true"))!.EditContext!;

    private static byte[] WorkZoneZip() {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)) {
            Add("workzone.json", """
                {"schemaVersion":"1.0","category":"WorkZone","title":"Oprindelig havnesag","summary":"Syntetisk materiale","language":"da","caseNumber":"SAMPLE-2026-001"}
                """);
            Add("aoi.geojson", """
                {"type":"Polygon","coordinates":[[[12,55],[13,55],[13,56],[12,56],[12,55]]]}
                """);

            void Add(string name, string content) {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }
}
