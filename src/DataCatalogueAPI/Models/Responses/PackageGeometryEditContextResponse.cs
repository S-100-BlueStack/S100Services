using System.Text.Json;
using System.Text.Json.Serialization;
using DataCatalague.Api.Domain;

namespace DataCatalague.Api.Models.V1;

public sealed record PackageGeometryEditResponse(JsonElement? Aoi, PackageDetailedGeometryResponse? DetailedGeometry,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PackageGeometryEditContextResponse? GeometryEditContext);

public sealed record PackageGeometryEditContextResponse(string PackageId, string? EditRevision, DateTime LastUpdatedUtc,
    string? ReadOnlyReason, bool OriginalAvailable, IReadOnlyList<string> EditableFields, IReadOnlyList<string>? ModifiedFields,
    IReadOnlyList<PackageGeometryEditFieldResponse> Fields, PackageGeometryComplexityResponse CurrentComplexity)
{
    public int ContractVersion => 1;
    public string ComparisonScope => "geometry";

    // A JSON null element means Original was requested and unavailable. A missing
    // element omits the coordinate payload on ordinary context reads and receipts.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement OriginalGeometry { get; init; }
}

public sealed record PackageGeometryEditFieldResponse(string Field, IReadOnlyList<string> AllowedModes,
    string? ReplacementReadOnlyReason, string Comparison, PackageGeometrySummary Current, PackageGeometrySummary? Original);

public sealed record PackageGeometryComplexityResponse(int? PositionCount, int? PartAndPointFeatureCount, string LimitStatus);
