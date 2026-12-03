using DataCatalague.Api.Models.V1;
using DataCatalogue.Api.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
[Trait("Category", "Integration")]
public sealed class PackageSearchEndpointTests(CatalogueFixture runtime) : CatalogueTest(runtime)
{
    [Fact]
    public async Task Search_matches_only_the_approved_fields_and_preserves_wire_values() {
        await this.CategoryAsync();
        const string title = "Ærø og Århus [.*]  + &=/%#";
        const ulong severity = 9007199254740993;
        var scope = new { title, refId = "Shared-reference", source = "Østersøbulletin", type = "type-only" };
        var first = await this.App.CreateAsync<PackageResponse>("/v1/packages", new {
            category = "test", absoluteUri = "https://example.org/uri-only/file-only.zip", esriJSON = Geometry,
            metaData = scope with { source = "First-source" },
            descriptions = new[] { new { language = "en", description = "<p>description-only</p>" } },
            severity,
        });
        var second = await this.PackageAsync(metadata: scope);
        var sparse = await this.PackageAsync(metadata: new { title = "", source = "" });
        await this.App.EventuallyAsync(async () => {
            var page = await this.PackagesAsync();
            return page.TotalCount == 3 && page.Items.Any(item => item.Id == first.Id && item.Severity == severity);
        });

        await ExpectIds(first.Id, first.Id);
        await ExpectIds(first.Id[..^1]);
        await ExpectIds(first.MetaData!.ShortId![1..].ToLowerInvariant(), first.Id);
        await ExpectIds("ærØ OG årHUS", first.Id, second.Id);
        await ExpectIds("SHARED-reference", first.Id, second.Id);
        await ExpectIds("øSTERSØ", second.Id);
        await ExpectIds("[.*]  + &=/%#", first.Id, second.Id);
        await ExpectIds("[.*] +");
        await ExpectIds("a\u030Arhus");
        await ExpectIds("Aero");
        foreach (var unrelated in new[] { "type-only", "description-only", "file-only", "uri-only", "example.org", "input.zip", "test" }) {
            await ExpectIds(unrelated);
        }
        await ExpectIds(sparse.Id, sparse.Id);
        using var result = await this.GetJson("/v1/packages" + Search(first.Id));
        var row = Assert.Single(result.RootElement.GetProperty("items").EnumerateArray());
        var metadata = row.GetProperty("metaData");
        Assert.Equal(title, metadata.GetProperty("title").GetString());
        Assert.Equal("First-source", metadata.GetProperty("source").GetString());
        Assert.Equal(severity, row.GetProperty("severity").GetUInt64());

        async Task ExpectIds(string query, params string[] ids) {
            var page = await this.PackagesAsync(Search(query));
            Assert.Equal(ids.Length, page.TotalCount);
            Assert.Equal(ids.Order(StringComparer.Ordinal), page.Items.Select(item => item.Id));
        }
    }

    [Fact]
    public async Task Query_presence_validation_and_paging_are_visible_in_raw_JSON() {
        await this.CategoryAsync();
        var package = await this.PackageAsync();
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync()).TotalCount == 1);
        using var legacy = await this.GetJson("/v1/packages");
        Assert.Equal(new[] { "items", "page", "pageSize", "totalCount", "totalPages" },
            legacy.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, legacy.RootElement.GetProperty("page").GetInt32());
        Assert.Equal(20, legacy.RootElement.GetProperty("pageSize").GetInt32());
        foreach (var query in new[] { "?q", "?q=", "?Q=", "?q=+%20", Search(new string(' ', 200)) }) {
            using var response = await this.Client.GetAsync("/v1/packages" + query);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore == true);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("", document.RootElement.GetProperty("appliedQuery").GetString());
            foreach (var property in legacy.RootElement.EnumerateObject()) {
                Assert.Equal(property.Value.GetRawText(), document.RootElement.GetProperty(property.Name).GetRawText());
            }
        }

        var maxLength = string.Concat(Enumerable.Repeat("\U0001F6A2", 100));
        using var noMatches = await this.GetJson("/v1/packages" + Search(maxLength));
        Assert.Equal(maxLength, noMatches.RootElement.GetProperty("appliedQuery").GetString());
        Assert.Equal(0, noMatches.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, noMatches.RootElement.GetProperty("totalPages").GetInt32());
        Assert.Empty(noMatches.RootElement.GetProperty("items").EnumerateArray());
        using var beyond = await this.GetJson("/v1/packages" + Search("  " + package.Id + "  ") + "&page=2147483647&pageSize=200");
        Assert.Equal(package.Id, beyond.RootElement.GetProperty("appliedQuery").GetString());
        Assert.Equal(int.MaxValue, beyond.RootElement.GetProperty("page").GetInt32());
        Assert.Equal(1, beyond.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, beyond.RootElement.GetProperty("totalPages").GetInt32());
        Assert.Empty(beyond.RootElement.GetProperty("items").EnumerateArray());

        foreach (var invalid in new[] { "?q=a&q=a", "?q=&Q", "?q=a&%51=b", "?q=%09private-query", "?q=private-query%0A", "?q=%00",
            Search(new string(' ', 201)), Search(new string('x', 201)), Search(maxLength + "x") }) {
            using var response = await this.Client.GetAsync("/v1/packages" + invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("private-query", json, StringComparison.Ordinal);
            using var problem = JsonDocument.Parse(json);
            Assert.Equal(400, problem.RootElement.GetProperty("status").GetInt32());
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("q", out _));
            Assert.False(problem.RootElement.TryGetProperty("appliedQuery", out _));
        }
        foreach (var invalid in new[] { "&page=0", "&pageSize=0", "&pageSize=201", "&assignmentStatus=unknown", "&assignmentStatus=assigned&assignmentStatus=assigned", "&hasPipeline=invalid", "&geometry=invalid-json" }) {
            using var response = await this.Client.GetAsync("/v1/packages?q=test" + invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        foreach (var route in new[] { "/v1/packages/geometry?q=ignored", "/v1/workspaces?q=ignored" }) {
            using var page = await this.GetJson(route);
            Assert.False(page.RootElement.TryGetProperty("appliedQuery", out _));
        }
        using var openApi = await this.GetJson("/openapi/v1.json");
        var paths = openApi.RootElement.GetProperty("paths");
        static IEnumerable<string?> Parameters(JsonElement route) => route.GetProperty("get").GetProperty("parameters")
            .EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString());
        Assert.Contains("q", Parameters(paths.GetProperty("/v1/packages")));
        Assert.DoesNotContain("q", Parameters(paths.GetProperty("/v1/packages/geometry")));
    }

    [Fact]
    public async Task Search_intersects_all_filters_before_paging_and_uses_current_AOIs() {
        await this.CategoryAsync();
        await this.CategoryAsync("other", "ZZ");
        var firstPipeline = await this.PipelineAsync();
        var secondPipeline = await this.PipelineAsync();
        await this.WorkspaceAsync(firstPipeline.Id, DistantGeometry);
        var candidates = new List<PackageResponse>();
        for (var index = 0; index < 4; index++) {
            candidates.Add(await this.PackageAsync(metadata: new { title = "Intersection survey" }));
        }
        var sorted = candidates.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        // Search the greatest canonical ID to prove that a later browse page is searched.
        var later = sorted[^1];
        var distant = await this.PackageAsync(DistantGeometry, metadata: new { title = "Intersection survey" });
        var other = await this.PackageAsync(category: "other", metadata: new { title = "Intersection survey" });
        var different = await this.PackageAsync(metadata: new { title = "Another title" });
        var firstBinding = await this.Bind(later.Id, firstPipeline.Id);
        Assert.Empty(firstBinding.Workspaces);
        await this.Bind(later.Id, secondPipeline.Id);
        await this.Bind(sorted[1].Id, firstPipeline.Id);
        await this.Bind(distant.Id, firstPipeline.Id);
        await this.Bind(other.Id, firstPipeline.Id);
        await this.Bind(different.Id, firstPipeline.Id);

        var filter = $"&category=test&hasPipeline=true&pipelineId={firstPipeline.Id}&assignmentStatus=assigned&geometry=" + Uri.EscapeDataString(Geometry);
        var query = Search("intersection") + filter;
        var legacyFilter = "?" + filter[1..];
        await this.App.EventuallyAsync(async () => {
            var page = await this.PackagesAsync(query);
            return page.TotalCount == 2 && page.Items.Any(item => item.Id == later.Id && item.PipelineBindings.Count == 2)
                && (await this.PackagesAsync()).TotalCount == 7 && (await this.PackagesAsync(legacyFilter)).TotalCount == 3;
        });

        Assert.NotEqual(later.Id, Assert.Single((await this.PackagesAsync("?pageSize=1")).Items).Id);
        Assert.Equal(later.Id, Assert.Single((await this.PackagesAsync(Search(later.Id) + "&pageSize=1")).Items).Id);
        var first = await this.PackagesAsync(query + "&pageSize=1");
        var second = await this.PackagesAsync(query + "&pageSize=1&page=2");
        Assert.Equal(2, first.TotalCount);
        Assert.Equal(2, second.TotalPages);
        Assert.Equal(sorted[1].Id, Assert.Single(first.Items).Id);
        var item = Assert.Single(second.Items);
        Assert.Equal(later.Id, item.Id);
        Assert.Equal("assigned", item.AssignmentStatus);
        Assert.Equal(new[] { firstPipeline.Id, secondPipeline.Id }.Order(StringComparer.Ordinal), item.PipelineBindings.Select(binding => binding.PipelineId));
        Assert.Equal(3, (await this.PackagesAsync(legacyFilter)).TotalCount);
        Assert.Equal(0, (await this.PackagesAsync(query.Replace("hasPipeline=true", "hasPipeline=false", StringComparison.Ordinal))).TotalCount);

        using var replacement = await this.Client.PutAsJsonAsync($"/v1/packages/{later.Id}/geometry", new { aoi = DistantGeometry, surfaces = DistantGeometry });
        Assert.Equal(HttpStatusCode.OK, replacement.StatusCode);
        var newLocation = Search(later.Id) + "&geometry=" + Uri.EscapeDataString(DistantGeometry);
        await this.App.EventuallyAsync(async () => (await this.PackagesAsync(newLocation)).TotalCount == 1);
        Assert.Equal(sorted[1].Id, Assert.Single((await this.PackagesAsync(query)).Items).Id);
    }

    [Fact]
    public async Task Search_respects_catalogue_access_and_retains_current_states_and_identity() {
        await this.CategoryAsync();
        var metadata = new { title = "Retained-record" };
        var neverBound = await this.PackageAsync(metadata: metadata);
        var discarded = await this.PackageAsync(metadata: metadata);
        var reopened = await this.PackageAsync(metadata: metadata);
        var unbound = await this.PackageAsync(metadata: metadata);
        var assigned = await this.PackageAsync(metadata: metadata);
        var pipeline = await this.PipelineAsync();
        await this.WorkspaceAsync(pipeline.Id, DistantGeometry);
        Assert.Empty((await this.Bind(assigned.Id, pipeline.Id)).Workspaces);
        var formerBinding = await this.Bind(unbound.Id, pipeline.Id);
        using var comment = await this.Client.PostAsJsonAsync($"/v1/packages/{unbound.Id}/binding-comments",
            new { operationId = Guid.NewGuid(), pipelineId = pipeline.Id, text = "Binding-note-only" });
        Assert.Equal(HttpStatusCode.OK, comment.StatusCode);
        using var removed = await this.Client.DeleteAsync("/v1/dispatcher/bindings/" + Uri.EscapeDataString(formerBinding.Id));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        await this.SetDiscarded(discarded.Id, true);
        await this.SetDiscarded(reopened.Id, true);
        await this.SetDiscarded(reopened.Id, false);
        var query = Search("retained-record");
        await this.App.EventuallyAsync(async () => {
            var page = await this.PackagesAsync(query);
            return page.TotalCount == 5 && page.Items.Any(item => item.Id == discarded.Id && item.AssignmentStatus == "discarded")
                && page.Items.Any(item => item.Id == assigned.Id && item.AssignmentStatus == "assigned")
                && page.Items.Where(item => item.Id == reopened.Id || item.Id == unbound.Id).All(item => item.AssignmentStatus == "notAssigned");
        });

        this.Client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await this.Client.GetAsync("/v1/packages" + query);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        this.User(@"PROD\reader");
        this.Client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var denied = await this.Client.GetAsync("/v1/packages" + query);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        this.Client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");

        var all = await this.PackagesAsync(query);
        Assert.Equal(new[] { assigned.Id, discarded.Id, neverBound.Id, reopened.Id, unbound.Id }.Order(StringComparer.Ordinal), all.Items.Select(item => item.Id));
        var bare = await this.PackagesAsync(query + "&hasPipeline=false&assignmentStatus=notAssigned");
        Assert.Equal(new[] { neverBound.Id, reopened.Id, unbound.Id }.Order(StringComparer.Ordinal), bare.Items.Select(item => item.Id));
        Assert.Equal(discarded.Id, Assert.Single((await this.PackagesAsync(query + "&assignmentStatus=discarded")).Items).Id);
        Assert.Equal(assigned.Id, Assert.Single((await this.PackagesAsync(query + "&pipelineId=" + pipeline.Id)).Items).Id);
        Assert.Empty((await this.PackagesAsync(Search("Binding-note-only"))).Items);
        Assert.Empty((await this.PackagesAsync(Search("Discard-reason-only"))).Items);

        var detail = (await this.Client.GetFromJsonAsync<PackageResponse>($"/v1/packages/{reopened.Id}"))!;
        Assert.Equal(reopened.Id, detail.Id);
        Assert.Equal("notAssigned", detail.AssignmentStatus);
        var decisions = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>($"/v1/packages/{reopened.Id}/history"))!;
        Assert.Equal(reopened.Id, decisions.PackageId);
        Assert.Contains(decisions.Items, item => item.EventType == "packageDiscarded" && item.CommentText == "Discard-reason-only");
        Assert.Contains(decisions.Items, item => item.EventType == "packageReopened");
        var former = (await this.Client.GetFromJsonAsync<PackageHistoryResponse>($"/v1/packages/{unbound.Id}/history"))!;
        Assert.Contains(former.Items, item => item.EventType == "bindingCommentAdded" && item.CommentText == "Binding-note-only");
        Assert.Contains(former.Items, item => item.EventType == "pipelineUnassigned" && item.PipelineId == pipeline.Id);
    }

    private static string Search(string term) => "?q=" + Uri.EscapeDataString(term);

    private Task<BindingResponse> Bind(string packageId, string pipelineId) =>
        this.App.CreateAsync<BindingResponse>("/v1/dispatcher/bindings", new { packageId, pipelineId });

    private async Task SetDiscarded(string id, bool discarded) {
        using var response = await this.Client.PutAsJsonAsync($"/v1/packages/{id}/discarded",
            new { operationId = Guid.NewGuid(), discarded, reason = discarded ? "Discard-reason-only" : null });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<JsonDocument> GetJson(string route) =>
        JsonDocument.Parse(await this.Client.GetStringAsync(route));
}
