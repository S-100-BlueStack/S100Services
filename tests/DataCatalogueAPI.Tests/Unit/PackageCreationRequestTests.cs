using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageCreationRequestTests
{
    private const string Polygon = """{"rings":[[[12,55],[12,56],[13,56],[13,55],[12,55]]],"spatialReference":{"wkid":4326}}""";
    private const string PointGroup = """{"points":[[12.2,55.2]],"spatialReference":{"wkid":4326}}""";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static IEnumerable<object?[]> CoverageCases() {
        foreach (var flag in new bool?[] { null, false, true }) {
            foreach (var aoi in new string?[] { null, Polygon, "", "  ", "{invalid", PointGroup,
                """{"rings":[[[12,55],[12,56],[13,56],[12,55]]]}""",
                """{"rings":[],"spatialReference":{"wkid":4326}}""",
                """{"rings":[[]],"spatialReference":{"wkid":4326}}""",
                """{"rings":[[[12,55],[12,56],[1e400,56],[12,55]]],"spatialReference":{"wkid":4326}}""" }) {
                foreach (var details in new[] { "none", "valid", "empty", "badPoints", "badCurves", "badSurfaces" }) {
                    var valid = (details is "none" or "valid") && (aoi == Polygon || aoi is null && flag == true && details == "valid");
                    yield return [flag, aoi, details, valid];
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(CoverageCases))]
    public void Direct_validation_uses_the_same_coverage_contract_as_JSON_requests(bool? flag, string? aoi, string details, bool expected) {
        var payload = new JsonObject { ["category"] = "GeneralSubmission", ["absoluteUri"] = "https://example.org/input.zip" };
        if (flag.HasValue) { payload["calculateSimplifiedAoiIfMissing"] = flag.Value; }
        if (aoi is not null) { payload["esriJSON"] = aoi; }
        if (details != "none") {
            payload["detailedGeometry"] = new JsonObject {
                ["aoi"] = Polygon,
                ["points"] = details switch { "valid" => PointGroup, "badPoints" => """{"points":[],"spatialReference":{"wkid":4326}}""", _ => null },
                ["curves"] = details == "badCurves" ? "" : null,
                ["surfaces"] = details == "badSurfaces" ? PointGroup : null,
            };
        }
        var request = payload.Deserialize<CreatePackageRequest>(Web)!;
        Assert.Equal(flag ?? false, request.CalculateSimplifiedAoiIfMissing);
        Assert.Equal(expected, Valid(request));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Explicit_null_AOI_has_the_same_policy_as_an_omitted_AOI(bool flag, bool expected) {
        var payload = new JsonObject {
            ["category"] = "GeneralSubmission", ["absoluteUri"] = "https://example.org/input.zip",
            ["calculateSimplifiedAoiIfMissing"] = flag, ["esriJSON"] = null,
            ["detailedGeometry"] = new JsonObject { ["aoi"] = Polygon, ["points"] = PointGroup },
        };
        Assert.Equal(expected, Valid(payload.Deserialize<CreatePackageRequest>(Web)!));
    }

    [Fact]
    public void Explicit_null_calculation_flag_is_invalid_even_with_valid_coverage() {
        var payload = new JsonObject {
            ["category"] = "GeneralSubmission", ["absoluteUri"] = "https://example.org/input.zip",
            ["calculateSimplifiedAoiIfMissing"] = null, ["esriJSON"] = Polygon,
        };
        Assert.Throws<JsonException>(() => payload.Deserialize<CreatePackageRequest>(Web));
    }

    [Fact]
    public void Nested_fallback_is_validated_when_used_and_does_not_override_supplied_coverage() {
        var details = new PackageGeometry("not a fallback polygon", PointGroup, null, null);
        Assert.True(Valid(new() { Category = "GeneralSubmission", AbsoluteUri = "https://example.org/input.zip", EsriJSON = Polygon, DetailedGeometry = details, CalculateSimplifiedAoiIfMissing = true }));
        Assert.False(Valid(new() { Category = "GeneralSubmission", AbsoluteUri = "https://example.org/input.zip", DetailedGeometry = details, CalculateSimplifiedAoiIfMissing = true }));
    }

    [Fact]
    public void Structural_validation_defers_topology_and_native_spatial_reference_resolution() {
        const string degenerate = """{"rings":[[[12,55],[12,56],[12,57],[12,55]]],"spatialReference":{"wkid":4326}}""";
        Assert.True(Valid(new() { Category = "GeneralSubmission", AbsoluteUri = "https://example.org/input.zip", EsriJSON = degenerate }));
    }

    [Theory]
    [InlineData("MarineAggregateExtraction")]
    [InlineData("WorkZone")]
    [InlineData("ENC")]
    [InlineData("Landdata")]
    [InlineData("CoastAndRock")]
    public void Archive_requests_ignore_the_flag_but_reject_overrides(string category) {
        foreach (var flag in new[] { false, true }) {
            var request = new CreatePackageRequest { Category = category, AbsoluteUri = "database://b538a105-cb34-490c-9d2b-3603f1a7837b", ImportFromArchive = true, CalculateSimplifiedAoiIfMissing = flag };
            Assert.True(Valid(request));
            foreach (var field in new[] { "esriJSON", "detailedGeometry", "metaData", "descriptions", "charts" }) {
                var payload = JsonSerializer.SerializeToNode(request, Web)!.AsObject();
                payload[field] = field switch {
                    "esriJSON" => JsonValue.Create(Polygon),
                    "detailedGeometry" => JsonSerializer.SerializeToNode(new PackageGeometry(Polygon, PointGroup, null, null), Web),
                    "metaData" => new JsonObject(),
                    _ => new JsonArray(),
                };
                Assert.False(Valid(payload.Deserialize<CreatePackageRequest>(Web)!));
            }
            Assert.False(Valid(new() { Category = category, AbsoluteUri = "file:///C:/input.zip", ImportFromArchive = true, CalculateSimplifiedAoiIfMissing = flag }));
            if (category is "ENC" or "Landdata" or "CoastAndRock") {
                Assert.False(Valid(new() { Category = category, AbsoluteUri = "https://example.org/input.zip", EsriJSON = Polygon, CalculateSimplifiedAoiIfMissing = flag }));
            }
        }
    }

    private static bool Valid(CreatePackageRequest request) => Validator.TryValidateObject(request, new ValidationContext(request), [], validateAllProperties: true);
}
