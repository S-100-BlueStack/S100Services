using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageDescriptionEndpointTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private const string EditQuery = "?includeEditContext=true";
    private const string V2 = "?contractVersion=2";

    [Fact]
    public async Task Raw_contract_negotiates_versions_and_projects_a_combined_edit_without_hiding_legacy_history() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        const string html = " <b>&lt; Ærø</b>\r\n\t ";
        var package = await this.App.CreateAsync<PackageResponse>("/v1/packages", new {
            category = "GeneralSubmission", absoluteUri = "https://example.org/source.zip",
            esriJSON = Geometry, metaData = new { title = "Description integration" },
            descriptions = new[] { new { language = "da", description = html } },
        });
        var path = $"/v1/packages/{package.Id}";
        using var v1 = await this.GetJson(path + EditQuery);
        using var explicitV1 = await this.GetJson(path + EditQuery + "&contractVersion=1");
        Assert.Equal(v1.RootElement.GetRawText(), explicitV1.RootElement.GetRawText());
        var legacyContext = v1.RootElement.GetProperty("editContext");
        Assert.Equal(new[] { "comparisonScope", "editRevision", "editableFields", "modifiedFields", "original", "readOnlyReason" },
            PropertyNames(legacyContext));
        Assert.False(legacyContext.GetProperty("original").TryGetProperty("descriptionSnapshot", out _));
        using var historyV1 = await this.GetJson(path + "/history?pageSize=1");
        Assert.Equal(new[] { "items", "nextBefore", "packageId" }, PropertyNames(historyV1.RootElement));
        using var explicitHistoryV1 = await this.GetJson(path + "/history?pageSize=1&contractVersion=1");
        Assert.Equal(historyV1.RootElement.GetRawText(), explicitHistoryV1.RootElement.GetRawText());
        var oldRow = historyV1.RootElement.GetProperty("items")[0];
        Assert.False(oldRow.TryGetProperty("descriptionChange", out _));
        var oldCursor = historyV1.RootElement.GetProperty("nextBefore").GetGuid();

        using var initial = await this.GetJson(path + EditQuery + "&contractVersion=2");
        var context = initial.RootElement.GetProperty("editContext");
        var token = context.GetProperty("editRevision").GetString();
        Assert.Equal(legacyContext.GetProperty("editRevision").GetString(), token);
        Assert.Equal(2, context.GetProperty("contractVersion").GetInt32());
        Assert.Equal("metadataSeverityAndDescriptions", context.GetProperty("comparisonScope").GetString());
        Assert.Equal(JsonValueKind.Null, context.GetProperty("descriptionEdit").GetProperty("readOnlyReason").ValueKind);
        Assert.Equal(html, context.GetProperty("original").GetProperty("descriptionSnapshot").GetProperty("entries")[0].GetProperty("description").GetString());

        var initialState = await this.PackageStateAsync(package.Id);
        var pipeline = await this.PipelineAsync();
        await this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId = package.Id, pipelineId = pipeline.Id });
        const string editor = "editor-fixture";
        this.User(editor);
        using var edit = await this.Patch(path + V2, $$"""
            {"expectedRevision":"{{token}}","metaData":{"title":"Description integration updated"},"severity":18446744073709551614,
             "descriptions":[{"currentIndex":0,"language":null},{"language":"en","text":" <tag>&lt; 😀e\u0301\r\n\t"}]}
            """);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.True(edit.Headers.CacheControl?.NoStore == true);
        using var receipt = JsonDocument.Parse(await edit.Content.ReadAsStringAsync());
        var result = receipt.RootElement;
        Assert.Equal(2, result.GetProperty("editContext").GetProperty("contractVersion").GetInt32());
        Assert.Equal("18446744073709551614", result.GetProperty("severity").GetRawText());
        Assert.Equal("assigned", result.GetProperty("assignmentStatus").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("descriptions")[0].GetProperty("language").ValueKind);
        Assert.Equal(html, result.GetProperty("descriptions")[0].GetProperty("description").GetString());
        Assert.Equal(" &lt;tag&gt;&amp;lt; 😀e\u0301\r\n\t", result.GetProperty("descriptions")[1].GetProperty("description").GetString());
        Assert.Equal(new[] { "metaData.title", "severity", "descriptions" },
            result.GetProperty("editContext").GetProperty("modifiedFields").EnumerateArray().Select(value => value.GetString()));

        using var ordinary = await this.GetJson(path, noStore: false);
        Assert.False(ordinary.RootElement.TryGetProperty("editContext", out _));
        Assert.Equal(result.GetProperty("descriptions").GetRawText(), ordinary.RootElement.GetProperty("descriptions").GetRawText());
        var state = await this.PackageStateAsync(package.Id);
        Assert.Equal(initialState.GeometryRef, state.GeometryRef);
        Assert.Equal(initialState.AbsoluteUri, state.AbsoluteUri);
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync("?q=Description%20integration%20updated"))
            .Items.SingleOrDefault()?.Descriptions?.Length == 2);
        var mcpReads = this.App.Services.GetRequiredService<IDataCatalogueReadService>();
        Assert.Equal(state.Descriptions, (await mcpReads.GetPackageAsync(package.Id, default)).Descriptions);
        Assert.Equal(state.Descriptions,
            Assert.Single((await mcpReads.GetPackagesAsync(null, null, 1, 20, null, null, default)).Items).Descriptions);

        foreach (var query in new[] { "", "?contractVersion=1", $"?before={oldCursor}" }) {
            using var refused = await this.Client.GetAsync(path + "/history" + query);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.True(refused.Headers.CacheControl?.NoStore == true);
            using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
            Assert.Equal("historyContractUpgradeRequired", problem.RootElement.GetProperty("reason").GetString());
            Assert.False(problem.RootElement.TryGetProperty("items", out _));
        }
        using var history = await this.GetJson(path + "/history" + V2);
        Assert.Equal(2, history.RootElement.GetProperty("contractVersion").GetInt32());
        var entries = history.RootElement.GetProperty("items").EnumerateArray().ToArray();
        var changed = Assert.Single(entries, item => item.GetProperty("eventType").GetString() == "descriptionsUpdated");
        Assert.Equal(editor, changed.GetProperty("actor").GetString());
        Assert.False(changed.TryGetProperty("changes", out _));
        var before = changed.GetProperty("descriptionChange").GetProperty("before");
        Assert.Equal(html, before[0].GetProperty("description").GetString());
        Assert.Equal(result.GetProperty("descriptions").GetRawText(), changed.GetProperty("descriptionChange").GetProperty("after").GetRawText());
        var operation = changed.GetProperty("editOperationId").GetGuid();
        var group = entries.Where(item => item.TryGetProperty("editOperationId", out var value) && value.GetGuid() == operation).ToArray();
        Assert.Equal(new[] { "descriptionsUpdated", "severityUpdated", "metadataUpdated" }, group.Select(item => item.GetProperty("eventType").GetString()));
        Assert.All(group, item => Assert.Equal(changed.GetProperty("occurredAtUtc").GetString(), item.GetProperty("occurredAtUtc").GetString()));
        var eventId = changed.GetProperty("id").GetGuid();
        using var profile = await this.Client.GetAsync(path + $"/history/{eventId}/profile");
        Assert.Equal(HttpStatusCode.NoContent, profile.StatusCode);
        using var missingProfile = await this.Client.GetAsync($"/v1/packages/missing/history/{eventId}/profile");
        Assert.Equal(HttpStatusCode.NotFound, missingProfile.StatusCode);

        using var legacyAfter = await this.GetJson(path + EditQuery);
        var legacyToken = legacyAfter.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString();
        using var legacySave = await this.Patch(path + "?contractVersion=1", $$"""{"expectedRevision":"{{legacyToken}}","severity":7}""");
        Assert.Equal(HttpStatusCode.OK, legacySave.StatusCode);
        using var saved = JsonDocument.Parse(await legacySave.Content.ReadAsStringAsync());
        Assert.False(saved.RootElement.GetProperty("editContext").TryGetProperty("contractVersion", out _));
        Assert.Equal(result.GetProperty("descriptions").GetRawText(), saved.RootElement.GetProperty("descriptions").GetRawText());
    }

    [Fact]
    public async Task A_general_submission_with_a_stored_zip_reference_keeps_its_archive_and_can_clear_the_last_entry() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true)) {
            using var entry = new StreamWriter(zip.CreateEntry("submission.json").Open());
            entry.Write("""{"title":"Synthetic survey","description":"<b>ZIP evidence</b>"}""");
        }
        var originalBytes = buffer.ToArray();
        using var upload = new MultipartFormDataContent();
        upload.Add(new ByteArrayContent(originalBytes), "File", "description-source.zip");
        using var stored = await this.Client.PostAsync("/v1/packages/repository", upload);
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        var reference = (await stored.Content.ReadFromJsonAsync<FileResponse>())!.AbsoluteUri!;
        var package = await this.App.CreateAsync<PackageResponse>("/v1/packages", new {
            category = "GeneralSubmission", absoluteUri = reference, esriJSON = Geometry,
            descriptions = new[] { new { language = "en", description = "<b>ZIP evidence</b>" } },
        });
        var path = $"/v1/packages/{package.Id}";
        using var initial = await this.GetJson(path + EditQuery + "&contractVersion=2");
        var token = initial.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString();
        using var edit = await this.Patch(path + V2, $$"""{"expectedRevision":"{{token}}","descriptions":[]}""");
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var receipt = (await edit.Content.ReadFromJsonAsync<PackageResponse>())!;
        Assert.Empty(receipt.Descriptions!);
        Assert.Equal(reference, receipt.AbsoluteUri);
        Assert.Equal(reference, (await this.PackageStateAsync(package.Id)).AbsoluteUri!.OriginalString);
        Assert.Equal("<b>ZIP evidence</b>", Assert.Single(receipt.EditContext!.Original!.DescriptionSnapshot!.Entries!).Description);
        var resources = this.App.Services.GetRequiredService<DispatcherResourceService>();
        var archive = await resources.ReadArchiveAsync(Guid.Parse(new Uri(reference).Host), 64 * 1024, default);
        Assert.Equal(originalBytes, archive!.Value.Data);
    }

    [Fact]
    public async Task Strict_request_formats_and_raw_body_boundaries_leave_rejected_revisions_unchanged() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var package = await this.PackageAsync(category: "GeneralSubmission");
        var path = $"/v1/packages/{package.Id}";
        using var initial = await this.GetJson(path + EditQuery + "&contractVersion=2");
        var token = initial.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString();
        var list = $$"""{"expectedRevision":"{{token}}","descriptions":[]}""";
        foreach (var value in new[] { "", "0", "02", "2.0", "3", "2&contractVersion=2", "2&ContractVersion=1", "%202" }) {
            using var badGet = await this.Client.GetAsync(path + EditQuery + "&contractVersion=" + value);
            using var badHistory = await this.Client.GetAsync(path + "/history?contractVersion=" + value);
            using var badPatch = await this.Patch(path + "?contractVersion=" + value, list);
            foreach (var response in new[] { badGet, badPatch }) {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore == true);
            }
            Assert.Equal(value == "3" ? HttpStatusCode.OK : HttpStatusCode.BadRequest, badHistory.StatusCode);
            Assert.True(badHistory.Headers.CacheControl?.NoStore == true);
            if (value == "3") {
                using var historyV3 = JsonDocument.Parse(await badHistory.Content.ReadAsStringAsync());
                Assert.Equal(3, historyV3.RootElement.GetProperty("contractVersion").GetInt32());
            }
        }
        using var invalidHistoryVersion = await this.Client.GetAsync(path + "/history?contractVersion=5");
        Assert.Equal(HttpStatusCode.BadRequest, invalidHistoryVersion.StatusCode);
        Assert.True(invalidHistoryVersion.Headers.CacheControl?.NoStore == true);
        using var noOptIn = await this.Client.GetAsync(path + V2);
        Assert.Equal(HttpStatusCode.BadRequest, noOptIn.StatusCode);
        using var legacy = await this.Patch(path, list);
        Assert.Equal(HttpStatusCode.BadRequest, legacy.StatusCode);

        var badLists = new[] {
            """null""", """{}""", """[null]""", """["string"]""", """[{}]""",
            """[{"language":null}]""", """[{"text":"missing language"}]""",
            """[{"language":null,"text":null}]""", """[{"language":null,"text":"\t \r\n"}]""",
            """[{"language":null,"text":"bad\uD800"}]""", """[{"language":null,"text":"bad\u0085"}]""",
            """[{"language":"en us","text":"bad"}]""", """[{"language":"en\u0000","text":"bad"}]""",
            """[{"Text":"case","language":"en"}]""", """[{"text":"one","t\u0065xt":"two","language":null}]""",
            """[{"text":"one","Text":"two","language":null}]""", """[{"description":"<b>raw</b>","language":"en"}]""",
            """[{"originalIndex":0,"language":null}]""", """[{"currentIndex":0,"originalIndex":0}]""",
            """[{"currentIndex":0},{"currentIndex":0}]""", """[{"originalIndex":0},{"originalIndex":0}]""",
            """[{"currentIndex":0}]""", """[{"originalIndex":99999999999999999999999999}]""",
            "[" + string.Join(",", Enumerable.Repeat("""{"language":null,"text":"x"}""", 17)) + "]",
            JsonSerializer.Serialize(new[] { new { language = new string('x', 65), text = "x" } }, Web),
            JsonSerializer.Serialize(new[] { new { language = "en", text = new string('x', 4097) } }, Web),
        }.Concat(new[] { "-0", "-1", "1.0", "1e0", "\"0\"", "null", "true" }.Select(value => "[{\"currentIndex\":" + value + "}]"));
        foreach (var invalid in badLists) {
            using var response = await this.Patch(path + V2, $$"""{"expectedRevision":"{{token}}","severity":0,"descriptions":{{invalid}}}""");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        foreach (var field in new[] { "actor", "absoluteUri", "category", "geometry", "charts", "displayScale", "pipelineBindings", "id", "contractVersion" }) {
            using var response = await this.Patch(path + V2, $$"""{"expectedRevision":"{{token}}","descriptions":[],"{{field}}":2}""");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var invalidUtf8 = new ByteArrayContent([0x7b, 0x22, 0xff, 0x22, 0x7d]);
        invalidUtf8.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var badBytes = await this.Client.PatchAsync(path + V2, invalidUtf8);
        Assert.Equal(HttpStatusCode.BadRequest, badBytes.StatusCode);

        foreach (var (url, body, limit) in new[] {
            (path, $$"""{"expectedRevision":"{{token}}","severity":18446744073709551615}""", 16384),
            (path + V2, list, 65536),
        }) {
            using var tooLong = await this.Patch(url, body.PadRight(limit + 1));
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
            using var tooLongStream = await this.PatchChunked(url, body.PadRight(limit + 1));
            Assert.Equal(HttpStatusCode.BadRequest, tooLongStream.StatusCode);
            using var acceptedStream = await this.PatchChunked(url, body.PadRight(limit));
            Assert.Equal(HttpStatusCode.OK, acceptedStream.StatusCode);
            using var accepted = await this.Patch(url, body.PadRight(limit));
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            using var receipt = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
            Assert.Equal(token, receipt.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString());
        }
        using var history = await this.GetJson(path + "/history");
        Assert.Equal(2, history.RootElement.GetProperty("items").GetArrayLength());
        var valid = JsonSerializer.Serialize(Enumerable.Repeat(new { language = new string('x', 64), text = "x" }, 16), Web);
        using var boundary = await this.Patch(path + V2, $$"""{"expectedRevision":"{{token}}","descriptions":{{valid}}}""");
        Assert.Equal(HttpStatusCode.OK, boundary.StatusCode);
        using var updated = JsonDocument.Parse(await boundary.Content.ReadAsStringAsync());
        var secondToken = updated.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString();
        var maximumText = JsonSerializer.Serialize(new string('x', 4096), Web);
        using var maxInput = await this.Patch(path + V2, $$"""{"expectedRevision":"{{secondToken}}","descriptions":[{"text":{{maximumText}},"language":null}]}""");
        Assert.Equal(HttpStatusCode.OK, maxInput.StatusCode);
    }

    [Fact]
    public async Task Encoded_snapshot_limit_is_checked_before_any_part_of_a_combined_write() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var package = await this.PackageAsync(category: "GeneralSubmission");
        var path = $"/v1/packages/{package.Id}";
        using var baseline = await this.GetJson(path + EditQuery + "&contractVersion=2");
        var token = baseline.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString();

        const string prefix = "&😀";
        var first = new string('x', 4096);
        var baseSize = JsonSerializer.SerializeToUtf8Bytes(
            new PackageDescription[] { new(null, first), new(null, "&amp;😀") }, Web).Length;
        var last = prefix + new string('y', 8192 - baseSize);
        using var rejected = await this.Patch(path + V2, Body(last + "z"));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var accepted = await this.Patch(path + V2, Body(last));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var receipt = (await accepted.Content.ReadFromJsonAsync<PackageResponse>())!;
        Assert.Equal("Updated", receipt.MetaData!.Title);
        Assert.Equal("&amp;" + last[1..], receipt.Descriptions![1].Description);
        Assert.Equal(8192, JsonSerializer.SerializeToUtf8Bytes(receipt.Descriptions, Web).Length);
        using var history = await this.GetJson(path + "/history" + V2);
        Assert.Equal(4, history.RootElement.GetProperty("items").GetArrayLength());

        string Body(string second) => JsonSerializer.Serialize(new {
            expectedRevision = token, metaData = new { title = "Updated" },
            descriptions = new[] { new { language = (string?)null, text = first }, new { language = (string?)null, text = second } },
        }, Web);
    }

    [Fact]
    public async Task OpenApi_documents_query_negotiation_and_legacy_history_conflict() {
        using var document = await this.GetJson("/openapi/v1.json", noStore: false);
        var paths = document.RootElement.GetProperty("paths");
        var packages = paths.GetProperty("/v1/packages/{id}");
        var history = paths.GetProperty("/v1/packages/{id}/history").GetProperty("get");
        foreach (var operation in new[] { packages.GetProperty("get"), packages.GetProperty("patch"), history }) {
            Assert.Contains(operation.GetProperty("parameters").EnumerateArray(),
                parameter => parameter.GetProperty("name").GetString() == "contractVersion" &&
                    parameter.GetProperty("in").GetString() == "query");
        }
        Assert.True(history.GetProperty("responses").TryGetProperty("409", out _));
    }

    [Fact]
    public async Task Legacy_metadata_and_version_two_descriptions_compete_on_the_same_revision() {
        await this.CategoryAsync("GeneralSubmission", "GS");
        var package = await this.PackageAsync(category: "GeneralSubmission");
        var path = $"/v1/packages/{package.Id}";
        using var body = await this.GetJson(path + EditQuery);
        var token = body.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString();
        var descriptions = $$"""{"expectedRevision":"{{token}}","descriptions":[{"language":null,"text":"new"}]}""";
        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var denied = await this.Patch(path + V2, descriptions);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        this.Client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");
        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await this.Patch(path + V2, descriptions);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        this.User(@"PROD\B222222");
        var responses = await Task.WhenAll(
            this.Patch(path, $$"""{"expectedRevision":"{{token}}","metaData":{"title":"Legacy"} }"""),
            this.Patch(path + V2, descriptions));
        using var accepted = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        using var rejected = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        using var conflict = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal("staleRevision", conflict.RootElement.GetProperty("reason").GetString());
        using var history = await this.GetJson(path + "/history" + V2);
        var entries = history.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, entries.Length);
        Assert.Single(entries, item => item.TryGetProperty("editOperationId", out _));
    }

    private async Task<JsonDocument> GetJson(string url, bool noStore = true) {
        using var response = await this.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (noStore) { Assert.True(response.Headers.CacheControl?.NoStore == true); }
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> Patch(string url, string value) {
        using var body = new StringContent(value, Encoding.UTF8, "application/json");
        return await this.Client.PatchAsync(url, body);
    }

    private async Task<HttpResponseMessage> PatchChunked(string url, string value) {
        using var request = new HttpRequestMessage(HttpMethod.Patch, url) {
            Content = new StreamContent(new NonSeekableBody(Encoding.UTF8.GetBytes(value))),
        };
        request.Headers.TransferEncodingChunked = true;
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        Assert.Null(request.Content.Headers.ContentLength);
        return await this.Client.SendAsync(request);
    }

    private static string[] PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();

    private sealed class NonSeekableBody(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
