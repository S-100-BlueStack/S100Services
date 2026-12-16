using DataCatalague.Api.Controllers;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Events;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalogue.Api.Tests.Infrastructure;
using DataCatalague.Api.Models;
using Eventuous;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace DataCatalogue.Api.Tests.Integration;

[Collection(CatalogueCollection.Name)]
public sealed class PackageMetadataBatchEndpointTests(CatalogueFixture runtime, ITestOutputHelper output)
{
    private const string BatchPath = "/v1/packages/metadata/batch";
    private const int BodyLimit = 256 * 1024;
    private static readonly DateTimeOffset EventTime = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Validates_the_entire_request_before_reading_any_package() {
        var probe = new ReadProbe(new InMemoryEventStore());
        await using var app = await this.OpenAsync(probe);
        var client = app.Client;
        var ids = Enumerable.Range(0, 200)
            .Select(index => new string('\u0800', 199) + (char)('\u1000' + index)).ToArray();
        var max = JsonSerializer.Serialize(new { packageIds = ids }, JsonSerializerOptions.Web);
        Assert.Equal(240616, Encoding.UTF8.GetByteCount(max));

        foreach (var invalid in new[] {
            "", "null", "[]", "{}", """{"packageIds":null}""", """{"packageIds":"id"}""",
            """{"packageIds":{}}""", """{"packageIds":[1]}""", """{"packageIds":[]}""",
            """{"packageIds":["valid",null]}""", """{"packageIds":["valid",""]}""",
            """{"packageIds":["valid","  "]}""", """{"packageIds":["valid"," padded"]}""",
            """{"packageIds":["valid","padded "]}""", """{"packageIds":["valid","bad::id"]}""",
            """{"packageIds":["valid","a\u007fb"]}""", """{"packageIds":["valid","a\ud800b"]}""",
            """{"packageIds":["valid","valid"]}""",
            JsonSerializer.Serialize(new { packageIds = new[] { "valid", new string('x', 201) } }),
            JsonSerializer.Serialize(new { packageIds = ids.Append("overflow") }),
        }) {
            using var response = await PostRawAsync(client, BatchPath, invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using (var unsupported = await PostRawAsync(client, BatchPath, max, "text/plain")) {
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupported.StatusCode);
        }
        using (var oversized = await PostRawAsync(client, BatchPath, max.PadRight(BodyLimit + 1))) {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        }
        Assert.Empty(probe.Exists);
        Assert.Empty(probe.Reads);

        using var success = await PostRawAsync(client, BatchPath, max);
        using var body = await ReadBatchAsync(success);
        Assert.Empty(body.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(ids, MissingIds(body.RootElement));
        Assert.Equal(200, probe.Exists.Count);
        Assert.Empty(probe.Reads);
    }

    [Fact]
    public async Task Body_read_size_exception_returns_413_after_the_resource_pipeline_unwinds() {
        var probe = new ReadProbe(new InMemoryEventStore());
        await using var app = await CatalogueApplication.CreateAsync(runtime, configureServices: services => {
            services.AddSingleton<IEventStore>(probe);
            services.Configure<MvcOptions>(options => options.InputFormatters.Insert(0, new BodySizeFailureFormatter()));
        });

        using var response = await PostRawAsync(app.Client, BatchPath, """{"packageIds":["valid"]}""");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        Assert.Empty(probe.Exists);
        Assert.Empty(probe.Reads);
    }

    [Fact]
    public async Task Uses_existing_access_and_path_base_and_documents_the_v1_post() {
        var probe = new ReadProbe(new InMemoryEventStore());
        await using var app = await this.OpenAsync(probe, "/api");
        var client = app.Client;
        using var openApi = JsonDocument.Parse(await client.GetStringAsync("/api/openapi/v1.json"));
        var paths = openApi.RootElement.GetProperty("paths");
        var operation = paths.GetProperty(BatchPath).GetProperty("post");
        var requestSchema = operation.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema");
        var ids = ResolveSchema(openApi.RootElement, requestSchema).GetProperty("properties").GetProperty("packageIds");
        Assert.Equal(1, ids.GetProperty("minItems").GetInt32());
        Assert.Equal(200, ids.GetProperty("maxItems").GetInt32());
        Assert.True(ids.GetProperty("uniqueItems").GetBoolean());
        Assert.Equal(200, ids.GetProperty("items").GetProperty("maxLength").GetInt32());
        var responses = operation.GetProperty("responses");
        var responseSchema = responses.GetProperty("200").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema");
        var properties = ResolveSchema(openApi.RootElement, responseSchema).GetProperty("properties");
        Assert.True(properties.TryGetProperty("items", out _));
        Assert.True(properties.TryGetProperty("missingPackageIds", out _));
        foreach (var code in new[] { "400", "401", "403", "413", "415", "500" }) {
            Assert.True(responses.TryGetProperty(code, out _), $"Missing documented response {code}.");
        }
        Assert.True(paths.GetProperty("/v1/packages/{id}").TryGetProperty("get", out _));

        var input = new { packageIds = new[] { "missing" } };
        client.DefaultRequestHeaders.Add("X-Test-DenyAccess", "true");
        using var denied = await client.PostAsJsonAsync("/api" + BatchPath, input);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-DenyAccess");
        client.DefaultRequestHeaders.Remove(TestAuthentication.UserHeader);
        using var anonymous = await client.PostAsJsonAsync("/api" + BatchPath, input);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Empty(probe.Exists);

        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, @"PROD\alice");
        using var allowed = await client.PostAsJsonAsync("/api" + BatchPath, input);
        using var body = await ReadBatchAsync(allowed);
        Assert.Empty(body.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { "missing" }, MissingIds(body.RootElement));

        var method = typeof(PackageController).GetMethod(nameof(PackageController.ReadPackageMetadataBatch))!;
        var cap = Assert.Single(method.CustomAttributes, attribute => attribute.AttributeType == typeof(RequestSizeLimitAttribute));
        Assert.Equal((long)BodyLimit, Assert.IsType<long>(Assert.Single(cap.ConstructorArguments).Value));
    }

    [Fact]
    public async Task Partitions_exact_ids_and_matches_GET_and_MCP_without_catalogue_projection() {
        const string richest = "legacy-source";
        const string retained = "Retained";
        const string unassigned = "retained";
        var store = new InMemoryEventStore();
        var probe = new ReadProbe(store);
        await using var app = await this.OpenAsync(probe);
        await SeedAsync(store, richest, 9007199254740993UL);
        await SeedAsync(store, retained, ulong.MaxValue, discarded: true, rich: false);
        await SeedAsync(store, unassigned, 0, rich: false);
        await SeedAsync(store, "unrelated", 23);
        var assignment = app.Services.GetRequiredService<PipelineAssignmentIndex>();
        assignment.Update(richest, "z-pipeline", true, 1);
        assignment.Update(richest, "a-pipeline", true, 2);
        assignment.Update(richest, "inactive-pipeline", false, 3);
        assignment.UpdateDecision(retained, true, 4);

        // Only the controller's authoritative store sees these events. The catalogue
        // subscription uses a different, empty concrete InMemoryEventStore.
        Assert.Empty((await app.Client.GetFromJsonAsync<PackageListResponse>("/v1/packages"))!.Items);
        var positionBefore = store.GetLastGlobalPosition();
        var requested = new[] { "SHORT-1", retained, richest, "RETAINED", unassigned };
        using var response = await app.Client.PostAsJsonAsync(BatchPath + "?includeEditContext=true&contractVersion=2",
            new { packageIds = requested });
        using var body = await ReadBatchAsync(response);
        var items = body.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { retained, richest, unassigned }, items.Select(Id));
        Assert.Equal(new[] { "SHORT-1", "RETAINED" }, MissingIds(body.RootElement));
        Assert.Equal(requested.Select(Stream), probe.Exists.ToArray());
        Assert.Equal(new[] { retained, richest, unassigned }.Select(Stream), probe.Reads.ToArray());
        Assert.Equal(1, probe.PeakReads);
        Assert.Equal(positionBefore, store.GetLastGlobalPosition());

        Assert.Equal("discarded", items[0].GetProperty("assignmentStatus").GetString());
        Assert.Equal("18446744073709551615", items[0].GetProperty("severity").GetRawText());
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("metaData").ValueKind);
        Assert.Equal("9007199254740993", items[1].GetProperty("severity").GetRawText());
        Assert.Equal("0", items[2].GetProperty("severity").GetRawText());
        Assert.Equal("notAssigned", items[2].GetProperty("assignmentStatus").GetString());
        var richItem = items[1];
        Assert.Equal("source.zip", richItem.GetProperty("fileName").GetString());
        Assert.Equal("/reference/source.zip", richItem.GetProperty("absoluteUri").GetString());
        Assert.Equal("assigned", richItem.GetProperty("assignmentStatus").GetString());
        Assert.Equal(new[] { "a-pipeline", "z-pipeline" }, richItem.GetProperty("pipelineBindings").EnumerateArray()
            .Select(binding => binding.GetProperty("pipelineId").GetString()));
        Assert.Equal(new[] { "da", "en" }, richItem.GetProperty("descriptions").EnumerateArray()
            .Select(description => description.GetProperty("language").GetString()));
        Assert.Equal("<p>Dansk</p>", richItem.GetProperty("descriptions")[0].GetProperty("description").GetString());
        Assert.Equal("0042", richItem.GetProperty("charts")[0].GetProperty("chartNumber").GetString());
        Assert.Equal(20000, richItem.GetProperty("displayScale").GetProperty("minimumDisplayScale").GetInt64());
        Assert.Equal(EventTime.AddMinutes(1), richItem.GetProperty("lastUpdatedUtc").GetDateTimeOffset());

        var mcpReads = app.Services.GetRequiredService<IDataCatalogueReadService>();
        foreach (var item in items) {
            Assert.False(item.TryGetProperty("editContext", out _));
            using var single = JsonDocument.Parse(await app.Client.GetStringAsync("/v1/packages/" + Id(item)));
            Assert.True(JsonElement.DeepEquals(single.RootElement, item));
            var mcp = JsonSerializer.SerializeToElement(await mcpReads.GetPackageAsync(Id(item), default), JsonSerializerOptions.Web);
            Assert.True(JsonElement.DeepEquals(mcp, item));
        }

        // The existing opt-in GET and History use the concrete event store.
        var normalStore = app.Services.GetRequiredService<InMemoryEventStore>();
        await SeedAsync(normalStore, richest, 9007199254740993UL);
        var path = "/v1/packages/" + richest;
        using var v1 = JsonDocument.Parse(await app.Client.GetStringAsync(path + "?includeEditContext=true"));
        using var v2 = JsonDocument.Parse(await app.Client.GetStringAsync(path + "?includeEditContext=true&contractVersion=2"));
        Assert.True(v1.RootElement.TryGetProperty("editContext", out var original));
        Assert.True(v2.RootElement.GetProperty("editContext").TryGetProperty("descriptionEdit", out _));
        var beforeHistory = await app.Client.GetStringAsync(path + "/history?contractVersion=2");
        using var repeated = await app.Client.PostAsJsonAsync(BatchPath, new { packageIds = new[] { richest } });
        using var allFound = await ReadBatchAsync(repeated);
        Assert.Equal(richest, Id(Assert.Single(allFound.RootElement.GetProperty("items").EnumerateArray())));
        Assert.Empty(MissingIds(allFound.RootElement));
        using var editAfter = JsonDocument.Parse(await app.Client.GetStringAsync(path + "?includeEditContext=true"));
        Assert.Equal(original.GetProperty("editRevision").GetString(),
            editAfter.RootElement.GetProperty("editContext").GetProperty("editRevision").GetString());
        Assert.Equal(beforeHistory, await app.Client.GetStringAsync(path + "/history?contractVersion=2"));
    }

    [Fact]
    public async Task Disappearance_is_missing_but_other_failures_abort_without_partial_results() {
        var store = new InMemoryEventStore();
        var probe = new ReadProbe(store);
        await using var app = await this.OpenAsync(probe);
        await SeedAsync(store, "first", 1);
        await SeedAsync(store, "vanishing", 2);
        await SeedAsync(store, "last", 3);
        await SeedAsync(store, "corrupt", 4, stateId: "different-id");
        await store.AppendEvents(Stream("no-identity"), ExpectedStreamVersion.NoStream,
            [Event(new PackagesEvents.V1.SeverityUpdated(1, EventTime))], default);
        await store.AppendEvents(Stream("invalid-source"), ExpectedStreamVersion.NoStream, [
            Event(new PackagesEvents.V1.PackageCreated("invalid-source", "GeneralSubmission",
                "synthetic.zip", "http://[private-value", "synthetic-aoi", null, null, EventTime)),
        ], default);

        probe.BeforeRead = (stream, token) => stream.Equals(Stream("vanishing"))
            ? store.DeleteStream(stream, ExpectedStreamVersion.Any, token) : Task.CompletedTask;
        using var mixed = await app.Client.PostAsJsonAsync(BatchPath, new { packageIds = new[] { "first", "vanishing", "last" } });
        using var body = await ReadBatchAsync(mixed);
        Assert.Equal(new[] { "first", "last" }, body.RootElement.GetProperty("items").EnumerateArray().Select(Id));
        Assert.Equal(new[] { "vanishing" }, MissingIds(body.RootElement));

        probe.BeforeRead = (stream, _) => stream.Equals(Stream("last"))
            ? throw new IOException("Synthetic private-value diagnostic.") : Task.CompletedTask;
        foreach (var broken in new[] { "last", "corrupt", "no-identity", "invalid-source" }) {
            probe.Reset();
            using var failed = await app.Client.PostAsJsonAsync(BatchPath, new { packageIds = new[] { "first", broken, "never" } });
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            var error = await failed.Content.ReadAsStringAsync();
            Assert.DoesNotContain("private-value", error, StringComparison.Ordinal);
            using var problem = JsonDocument.Parse(error);
            Assert.False(problem.RootElement.TryGetProperty("items", out _));
            Assert.False(problem.RootElement.TryGetProperty("missingPackageIds", out _));
            Assert.Equal(new[] { "first", broken }.Select(Stream), probe.Exists.ToArray());
            Assert.Equal(new[] { "first", broken }.Select(Stream), probe.Reads.ToArray());
        }
    }

    [Fact]
    public async Task Cancellation_before_work_or_during_a_read_stops_the_batch() {
        var store = new InMemoryEventStore();
        var probe = new ReadProbe(store);
        await using var app = await this.OpenAsync(probe);
        await SeedAsync(store, "first", 1);
        await SeedAsync(store, "middle", 2);
        using var scope = app.Services.CreateScope();
        var controller = scope.ServiceProvider.GetRequiredService<PackageController>();
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var request = new PackageMetadataBatchRequest { PackageIds = ["first", "middle", "never"] };

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.ReadPackageMetadataBatch(request, cancelled.Token));
        Assert.Empty(probe.Exists);
        Assert.Empty(probe.Reads);

        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var source = new CancellationTokenSource();
        probe.BeforeRead = async (stream, token) => {
            if (stream.Equals(Stream("middle"))) {
                started.SetResult(token);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        };
        var pending = controller.ReadPackageMetadataBatch(request, source.Token);
        try {
            Assert.Equal(source.Token, await started.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally {
            source.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(new[] { "first", "middle" }.Select(Stream), probe.Exists.ToArray());
        Assert.Equal(probe.Exists.ToArray(), probe.Reads.ToArray());
        Assert.Equal(1, probe.PeakReads);
    }

    [Fact]
    public void Package_response_preserves_nullable_severity_without_edit_context() {
        var item = new PackageResponse { Id = "null-severity", Category = null, FileName = "fixture.zip", AbsoluteUri = null };
        var body = JsonSerializer.SerializeToElement(new PackageMetadataBatchResponse([item], []), JsonSerializerOptions.Web);
        var serialized = body.GetProperty("items")[0];
        Assert.Equal(JsonValueKind.Null, serialized.GetProperty("severity").ValueKind);
        Assert.False(serialized.TryGetProperty("editContext", out _));
        Assert.Empty(MissingIds(body));
    }

    [Theory]
    [InlineData(25, 1)]
    [InlineData(250, 2)]
    [InlineData(2500, 13)]
    public async Task Comparable_read_paths_return_identical_metadata_with_bounded_request_counts(int count, int batchCount) {
        var store = new InMemoryEventStore();
        var probe = new ReadProbe(store);
        await using var app = await this.OpenAsync(probe);
        var ids = Enumerable.Range(0, count).Select(index => $"fixture-{index:D6}").ToArray();
        var assignments = app.Services.GetRequiredService<PipelineAssignmentIndex>();
        for (var index = 0; index < count; index++) {
            await SeedAsync(store, ids[index], 9007199254740993UL + (ulong)index, descriptionSize: 360);
            for (var binding = 0; binding < index % 3; binding++) {
                assignments.Update(ids[index], $"fixture-pipeline-{binding}", true, 1);
            }
        }
        var positionBefore = store.GetLastGlobalPosition();

        // Warm both endpoints and the JSON serializer before the three measured pairs.
        _ = await MeasureAsync(batch: false);
        _ = await MeasureAsync(batch: true);
        var singleTimes = new List<double>();
        var batchTimes = new List<double>();
        for (var run = 1; run <= 3; run++) {
            var firstIsBatch = run % 2 == 0;
            var first = await MeasureAsync(firstIsBatch);
            var second = await MeasureAsync(!firstIsBatch);
            var single = firstIsBatch ? second : first;
            var batch = firstIsBatch ? first : second;
            Assert.Equal(ids.Length, single.Items.Count);
            Assert.Equal(ids.Length, batch.Items.Count);
            foreach (var id in ids) {
                Assert.True(JsonElement.DeepEquals(single.Items[id], batch.Items[id]), $"Metadata mismatch for {id}.");
            }

            singleTimes.Add(single.ElapsedMs);
            batchTimes.Add(batch.ElapsedMs);
            foreach (var (name, sample) in new[] { ("single", single), ("batch", batch) }) {
                output.WriteLine(FormattableString.Invariant(
                    $"TestHost count={count} run={run} mode={name} requests={sample.RequestCount} requestBodyBytes={sample.RequestBytes} responseBodyBytes={sample.ResponseBytes} exists={sample.ExistsCalls} readEnumerations={sample.ReadEnumerations} peakReadEnumerations={sample.PeakReads} missing=0 errors=0 elapsedMs={sample.ElapsedMs:F3}"));
            }
        }
        output.WriteLine(FormattableString.Invariant(
            $"TestHost count={count} warmMedianSingleMs={singleTimes.Order().ElementAt(1):F3} warmMedianBatchMs={batchTimes.Order().ElementAt(1):F3}"));
        Assert.Equal(positionBefore, store.GetLastGlobalPosition());

        async Task<Measurement> MeasureAsync(bool batch) {
            probe.Reset();
            var requests = ids.Chunk(batch ? 200 : 1).ToArray();
            var requestBytes = 0L;
            var responseBodies = new ConcurrentBag<byte[]>();
            var stopwatch = Stopwatch.StartNew();
            await Parallel.ForEachAsync(requests, new ParallelOptions { MaxDegreeOfParallelism = batch ? 2 : 6 },
                async (requestIds, token) => {
                    using var request = new HttpRequestMessage(batch ? HttpMethod.Post : HttpMethod.Get,
                        batch ? BatchPath : "/v1/packages/" + requestIds[0]);
                    if (batch) {
                        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { packageIds = requestIds });
                        Interlocked.Add(ref requestBytes, bytes.Length);
                        request.Content = new ByteArrayContent(bytes);
                        request.Content.Headers.ContentType = new("application/json");
                    }
                    using var response = await app.Client.SendAsync(request, token);
                    response.EnsureSuccessStatusCode();
                    responseBodies.Add(await response.Content.ReadAsByteArrayAsync(token));
                });
            stopwatch.Stop();

            var items = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var bytes in responseBodies) {
                using var document = JsonDocument.Parse(bytes);
                var root = document.RootElement;
                if (batch) {
                    Assert.Empty(MissingIds(root));
                    foreach (var item in root.GetProperty("items").EnumerateArray()) {
                        items.Add(Id(item), item.Clone());
                    }
                }
                else {
                    items.Add(Id(root), root.Clone());
                }
            }

            Assert.Equal(batch ? batchCount : count, responseBodies.Count);
            Assert.Equal(ids.Select(Stream).OrderBy(stream => (string)stream, StringComparer.Ordinal),
                probe.Exists.OrderBy(stream => (string)stream, StringComparer.Ordinal));
            Assert.Equal(ids.Select(Stream).OrderBy(stream => (string)stream, StringComparer.Ordinal),
                probe.Reads.OrderBy(stream => (string)stream, StringComparer.Ordinal));
            Assert.InRange(probe.PeakReads, 1, batch ? 2 : 6);
            return new(items, responseBodies.Count, requestBytes, responseBodies.Sum(bytes => (long)bytes.Length),
                probe.Exists.Count, probe.Reads.Count, probe.PeakReads, stopwatch.Elapsed.TotalMilliseconds);
        }
    }

    private sealed record Measurement(Dictionary<string, JsonElement> Items, int RequestCount, long RequestBytes,
        long ResponseBytes, int ExistsCalls, int ReadEnumerations, int PeakReads, double ElapsedMs);

    private Task<CatalogueApplication> OpenAsync(ReadProbe probe, string pathBase = "")
        => CatalogueApplication.CreateAsync(runtime, pathBase, services => services.AddSingleton<IEventStore>(probe));

    private static JsonElement ResolveSchema(JsonElement document, JsonElement schema)
        => schema.TryGetProperty("$ref", out var reference)
            ? document.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1])
            : schema;

    private static string Id(JsonElement item) => item.GetProperty("id").GetString()!;
    private static string?[] MissingIds(JsonElement result)
        => result.GetProperty("missingPackageIds").EnumerateArray().Select(id => id.GetString()).ToArray();

    private static async Task<JsonDocument> ReadBatchAsync(HttpResponseMessage response) {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
    }

    private static async Task<HttpResponseMessage> PostRawAsync(HttpClient client, string path, string value, string contentType = "application/json") {
        using var content = new StringContent(value, Encoding.UTF8, contentType);
        content.Headers.ContentLength = Encoding.UTF8.GetByteCount(value);
        return await client.PostAsync(path, content);
    }

    private static StreamName Stream(string id) => new StreamNameMap().GetStreamName(new PackageId(id));
    private static NewStreamEvent Event(object payload) => new(Guid.NewGuid(), payload, new());

    private static Task SeedAsync(InMemoryEventStore store, string id, ulong severity, bool discarded = false,
        bool rich = true, string? stateId = null, int descriptionSize = 0) {
        const string source = "https://example.org/reference/source.zip?redirect=/private-query#private-fragment";
        var events = new List<NewStreamEvent> {
            Event(new PackagesEvents.V1.PackageCreated(stateId ?? id, "GeneralSubmission", Path.GetFileName(source), source,
                "synthetic-aoi", rich ? new("SHORT-1", null, $"Fixture {id}", null, null, EventTime) : null,
                rich ? new DisplayScale(1, 20000) : null, EventTime,
                rich ? [new("da", "<p>Dansk</p>" + new string('x', descriptionSize)), new("en", "<p>English</p>")] : null,
                rich ? [new("0042", 7)] : null)),
            Event(new PackagesEvents.V1.SeverityUpdated(severity, EventTime.AddMinutes(1))),
        };
        if (discarded) {
            events.Add(Event(new PackagesEvents.V1.PackageDiscarded(Guid.NewGuid(), "Fixture", @"PROD\alice", EventTime.AddMinutes(2))));
        }
        return store.AppendEvents(Stream(id), ExpectedStreamVersion.NoStream, events, default);
    }

    private sealed class BodySizeFailureFormatter : IInputFormatter, IInputFormatterExceptionPolicy
    {
        public InputFormatterExceptionPolicy ExceptionPolicy => InputFormatterExceptionPolicy.MalformedInputExceptions;

        public bool CanRead(InputFormatterContext context) => context.ModelType == typeof(PackageMetadataBatchRequest);

        // Fault injection exercises MVC's model-binding exception path without relying on TestHost's transport limits.
        public Task<InputFormatterResult> ReadAsync(InputFormatterContext context)
            => Task.FromException<InputFormatterResult>(new BadHttpRequestException(
                "Synthetic request body limit failure.", StatusCodes.Status413PayloadTooLarge));
    }

    internal sealed class ReadProbe(InMemoryEventStore store) : IEventStore
    {
        private int _activeReads;
        private int _peakReads;
        internal ConcurrentQueue<StreamName> Exists { get; } = new();
        internal ConcurrentQueue<StreamName> Reads { get; } = new();
        internal int PeakReads => this._peakReads;
        internal Func<StreamName, CancellationToken, Task>? BeforeRead { get; set; }
        internal void Reset() {
            Assert.Equal(0, Volatile.Read(ref this._activeReads));
            this.Exists.Clear();
            this.Reads.Clear();
            this._peakReads = 0;
        }

        public Task<bool> StreamExists(StreamName streamName, CancellationToken cancellationToken) {
            this.Exists.Enqueue(streamName);
            return store.StreamExists(streamName, cancellationToken);
        }

        public async IAsyncEnumerable<StreamEvent> ReadEvents(StreamName stream, StreamReadPosition start, int count,
            [EnumeratorCancellation] CancellationToken cancellationToken) {
            this.Reads.Enqueue(stream);
            var active = Interlocked.Increment(ref this._activeReads);
            var peak = Volatile.Read(ref this._peakReads);
            while (active > peak) {
                var previous = Interlocked.CompareExchange(ref this._peakReads, active, peak);
                if (previous == peak) { break; }
                peak = previous;
            }
            try {
                if (this.BeforeRead is { } beforeRead) { await beforeRead(stream, cancellationToken); }
                await foreach (var item in store.ReadEvents(stream, start, count, cancellationToken)) {
                    yield return item;
                }
            }
            finally {
                Interlocked.Decrement(ref this._activeReads);
            }
        }

        public IAsyncEnumerable<StreamEvent> ReadEventsBackwards(StreamName stream, StreamReadPosition start, int count,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected reverse event read.");

        public Task<AppendEventsResult> AppendEvents(StreamName stream, ExpectedStreamVersion expectedVersion,
            IReadOnlyCollection<NewStreamEvent> events, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Unexpected append.");

        public Task<AppendEventsResult[]> AppendEvents(IReadOnlyCollection<NewStreamAppend> appends, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Unexpected append.");

        public Task TruncateStream(StreamName stream, StreamTruncatePosition truncatePosition, ExpectedStreamVersion expectedVersion,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected truncate.");

        public Task DeleteStream(StreamName stream, ExpectedStreamVersion expectedVersion, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Unexpected delete.");
    }
}
