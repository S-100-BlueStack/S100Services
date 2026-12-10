using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using DataCatalague.Api.Configuration;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageGeometryEditTests
{
    internal static readonly string Revision = new('A', 64);

    [Theory]
    [InlineData("")]
    [InlineData(""","aoi":{"mode":"clear"}""")]
    [InlineData(""","aoi":{"mode":"retain"}""")]
    [InlineData(""","aoi":null""")]
    [InlineData(""","aoi":{"mode":"calculate","fallbackAoi":{}}""")]
    [InlineData(""","aoi":{"mode":"calculate","Mode":"calculate"}""")]
    [InlineData(""","detailedGeometry":{}""")]
    [InlineData(""","detailedGeometry":{"points":{"mode":"replace","geometries":[]}}""")]
    [InlineData(""","aoi":{"mode":"calculate"},"actor":"profile" """)]
    public async Task Invalid_operation_grammar_is_rejected(string operations) {
        var error = await Assert.ThrowsAsync<PackageGeometryEditException>(() => Parse(Request(operations)));
        Assert.Equal("invalidGeometryRequest", error.Reason);
    }

    [Theory]
    [InlineData("""{"x":181,"y":0,"spatialReference":{"wkid":4326}}""")]
    [InlineData("""{"x":0,"y":1e999,"spatialReference":{"wkid":4326}}""")]
    [InlineData("""{"x":0,"y":0,"spatialReference":{"wkid":4326,"latestWkid":4326}}""")]
    [InlineData("""{"points":[[12,55,0]],"spatialReference":{"wkid":4326}}""")]
    [InlineData("""{"x":0,"y":0,"hasM":true,"spatialReference":{"wkid":4326}}""")]
    public async Task Invalid_point_coordinates_or_spatial_reference_are_rejected(string geometry) {
        var error = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            Parse(Request($$$""","detailedGeometry":{"points":{"mode":"replace","geometries":[{{{geometry}}}]}}""")));
        Assert.Equal("invalidGeometry", error.Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Raw_body_limit_counts_padding_for_declared_and_streamed_bodies(bool declared) {
        var valid = Request(""","detailedGeometry":{"curves":{"mode":"clear"}}""");
        var length = PackageGeometryEditInputFormatter.MaximumBytes;
        byte[] padded = Encoding.UTF8.GetBytes(valid.PadRight(length + 1));
        using var exactly = new MemoryStream(padded, 0, length);
        var accepted = await PackageGeometryEditInputFormatter.ReadAsync(exactly, declared ? length : null, default);
        Assert.Equal("clear", accepted.DetailedGeometry!.Curves!.Mode);
        using var extra = new MemoryStream(padded, writable: false);
        var error = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            PackageGeometryEditInputFormatter.ReadAsync(extra, declared ? padded.Length : null, default));
        Assert.Equal(413, error.Status);
    }

    [Fact]
    public async Task Invalid_utf8_and_excessive_depth_are_rejected() {
        using var invalid = new MemoryStream([0x7b, 0x22, 0xff, 0x22, 0x7d]);
        var failure = await Assert.ThrowsAsync<PackageGeometryEditException>(() =>
            PackageGeometryEditInputFormatter.ReadAsync(invalid, null, default));
        Assert.Equal("invalidGeometryRequest", failure.Reason);
        var deep = Request(""","aoi":""" + new string('[', 12) + "0" + new string(']', 12));
        var error = await Assert.ThrowsAsync<PackageGeometryEditException>(() => Parse(deep));
        Assert.Equal("invalidGeometryRequest", error.Reason);
    }

    [Theory]
    [InlineData(150000, true)]
    [InlineData(150001, false)]
    public async Task Position_limit_counts_every_duplicate_multipoint_position(int count, bool accepted) {
        var positions = string.Join(",", Enumerable.Repeat("[12,55]", count));
        var body = Request($$$""","detailedGeometry":{"points":{"mode":"replace","geometries":[{"points":[{{{positions}}}],"spatialReference":{"wkid":4326}}]}}""");
        if (accepted) {
            var result = await Parse(body);
            Assert.Equal(count, result.DetailedGeometry!.Points!.Geometries!.Single().GetProperty("points").GetArrayLength());
        }
        else {
            var error = await Assert.ThrowsAsync<PackageGeometryEditException>(() => Parse(body));
            Assert.Equal("geometryLimitExceeded", error.Reason);
        }
    }

    [Theory]
    [InlineData(10000, true)]
    [InlineData(10001, false)]
    public async Task Feature_limit_counts_each_point_feature(int count, bool accepted) {
        var points = string.Join(",", Enumerable.Repeat("""{"x":12,"y":55,"spatialReference":{"wkid":4326}}""", count));
        var body = Request($$$""","detailedGeometry":{"points":{"mode":"replace","geometries":[{{{points}}}]}}""");
        if (accepted) {
            var result = await Parse(body);
            Assert.Equal(count, result.DetailedGeometry!.Points!.Geometries!.Count);
        }
        else {
            var error = await Assert.ThrowsAsync<PackageGeometryEditException>(() => Parse(body));
            Assert.Equal("geometryLimitExceeded", error.Reason);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Original_detail_depends_on_creation_append_boundaries(bool atomic, bool originalDetail) {
        const string id = "package";
        var store = new InMemoryEventStore();
        var stream = new StreamNameMap().GetStreamName(new PackageId(id));
        var utc = DateTimeOffset.UtcNow;
        NewStreamEvent[] created = [
            Event(new PackageCreated(id, "GeneralSubmission", "fixture", "https://example.org/input", "aoi", null, null, utc)),
            Event(new SeverityUpdated(1, utc)),
        ];
        var details = Event(new DetailedGeometryAdded("point", null, null, utc));
        if (originalDetail) { created = [.. created, details]; }
        if (atomic) {
            await store.AppendEvents([new NewStreamAppend(stream, ExpectedStreamVersion.NoStream, created)], default);
        }
        else { await store.AppendEvents(stream, ExpectedStreamVersion.NoStream, created, default); }
        if (!originalDetail) { await store.AppendEvents(stream, new ExpectedStreamVersion(1), [details], default); }

        var snapshot = PackageGeometryEditSnapshot.Read(store, stream, id, default)!;
        Assert.Equal(details.Id, snapshot.Head);
        Assert.Equal(PackageEditorService.Revision(id, 2, details.Id), snapshot.Revision);
        Assert.Equal("point", snapshot.State.DetailedGeometry!.PointRef);
        Assert.NotNull(snapshot.Original);
        Assert.Equal(originalDetail ? "point" : null, snapshot.Original!.DetailedGeometry?.PointRef);
        Assert.True(store.HasPackageGeometryHead(stream, 2, snapshot.Head, default));
        Assert.False(store.HasPackageGeometryHead(stream, 2, Guid.NewGuid(), default));
    }

    [Fact]
    public void Event_round_trip_preserves_legacy_fingerprint_and_optional_immutable_summary() {
        var web = JsonSerializerOptions.Web;
        var legacy = new GeometryReplaced("aoi", new(null, null, null), DateTimeOffset.UtcNow, "old-fingerprint", "editor");
        var json = JsonSerializer.SerializeToElement(legacy, web);
        Assert.False(json.TryGetProperty("geometryChange", out _));
        Assert.Equal("old-fingerprint", json.Deserialize<GeometryReplaced>(web)!.RequestHash);
        var shape = new PackageGeometrySummary(true, 1, 1, 5, ["polygon"]);
        var evidence = new PackageGeometryChange([new PackageGeometryGroupChange("aoi", "replace", shape, shape)]);
        var current = legacy with { RequestHash = null, GeometryChange = evidence };
        Assert.True(JsonSerializer.Deserialize<GeometryReplaced>(JsonSerializer.Serialize(current, web), web)!.GeometryChange!.IsValid());
        Assert.False((evidence with { Groups = ImmutableArray.Create(evidence.Groups[0], evidence.Groups[0]) }).IsValid());
        Assert.False((evidence with { Groups = [evidence.Groups[0] with { Mode = "clear" }] }).IsValid());
    }

    private static NewStreamEvent Event(object payload) => new(Guid.NewGuid(), payload, new());
    private static string Request(string operations) => $$"""{"expectedRevision":"{{Revision}}"{{operations}}}""";

    private static async Task<DataCatalague.Api.Models.V1.PackageGeometryEditRequest> Parse(string body) {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
        return await PackageGeometryEditInputFormatter.ReadAsync(stream, stream.Length, default);
    }
}
