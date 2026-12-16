using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageReferenceTests
{
    [Theory]
    [InlineData("")]
    [InlineData(",\"referencedPackageIds\":null")]
    [InlineData(",\"referencedPackageIds\":[]")]
    public void Earlier_creation_events_replay_without_references(string extra) {
        var json = $$"""
            {"packageId":"p","category":"test","fileName":"test.zip","absoluteUri":"https://example.org/test.zip",
             "geometryRef":"aoi","utc":"2026-01-01T00:00:00Z","actor":"creator"{{extra}}}
            """;
        var created = JsonSerializer.Deserialize<PackageCreated>(json, JsonSerializerOptions.Web)!;
        Assert.Equal("creator", created.Actor);
        Assert.Empty(new PackageState().When(created).ReferencedPackageIds);
    }

    [Fact]
    public async Task Aggregate_captures_order_and_replays_an_immutable_creation_snapshot() {
        var ids = new[] { "z", "A", "a" };
        var package = new Package();
        await package.CreatePackage("p", "test", "test.zip", "https://example.org/test.zip", "aoi",
            ulong.MaxValue, null, null, actor: "creator", referencedPackageIds: ids);
        ids[0] = "changed";
        var created = Assert.IsType<PackageCreated>(package.Changes.First());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)created.ReferencedPackageIds)[0] = "changed");
        var expected = new[] { "z", "A", "a" };
        Assert.Equal(expected, created.ReferencedPackageIds);
        Assert.Equal(expected, package.State.ReferencedPackageIds);
        Assert.Equal("V1.PackageCreated", new DefaultEventSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web)).SerializeEvent(created).EventType);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(created, JsonSerializerOptions.Web);
        var replay = new PackageState().When(JsonSerializer.Deserialize<PackageCreated>(bytes, JsonSerializerOptions.Web)!);
        Assert.Equal(expected, replay.ReferencedPackageIds);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)replay.ReferencedPackageIds)[0] = "changed");
        Assert.Equal(expected, created.ReferencedPackageIds);
    }

    [Fact]
    public async Task Explicit_aggregate_identity_cannot_reference_itself() {
        var package = new Package();
        await Assert.ThrowsAsync<ArgumentException>(() => package.CreatePackage("p", "test", "test.zip",
            "https://example.org/test.zip", "aoi", 0, null, null, referencedPackageIds: ["p"]));
        Assert.Empty(package.Changes);
    }

    [Fact]
    public void Both_create_modes_validate_exact_ids_before_any_target_lookup() {
        var maximum = string.Concat(Enumerable.Repeat("\U0001F6A2", 100));
        var ids = Enumerable.Range(1, 197).Select(i => $"item-{i}").Append("A").Append("a").Append(maximum).ToArray();
        foreach (var archive in new[] { true, false }) {
            Assert.True(Valid(ids, archive));
            Assert.False(Valid([.. ids, "overflow"], archive));
            foreach (var invalid in new[] { "", " ", " padded", "padded ", "a::b", "a\u007fb", "\ud800", maximum + "x", "first", null }) {
                Assert.False(Valid(["first", invalid!], archive));
            }
        }

        static bool Valid(string[] ids, bool archive) {
            var request = new CreatePackageRequest {
                Category = archive ? "WorkZone" : "GeneralSubmission",
                AbsoluteUri = archive ? $"database://{Guid.NewGuid():D}" : "https://example.org/test.zip",
                ImportFromArchive = archive,
                EsriJSON = archive ? null : """{"rings":[[[12,55],[12,56],[13,56],[12,55]]],"spatialReference":{"wkid":4326}}""",
                ReferencedPackageIds = ids,
            };
            return Validator.TryValidateObject(request, new ValidationContext(request), [], true);
        }
    }
}