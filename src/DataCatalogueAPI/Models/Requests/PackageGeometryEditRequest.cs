using System.Text.Json;

namespace DataCatalague.Api.Models.V1;

public sealed record PackageGeometryEditRequest(string ExpectedRevision, PackageGeometryOperation? Aoi,
    PackageDetailedGeometryOperations? DetailedGeometry)
{
    internal PackageGeometryOperation?[] Operations =>
        [this.Aoi, this.DetailedGeometry?.Points, this.DetailedGeometry?.Curves, this.DetailedGeometry?.Surfaces];
}

public sealed record PackageDetailedGeometryOperations(PackageGeometryOperation? Points, PackageGeometryOperation? Curves,
    PackageGeometryOperation? Surfaces);

public sealed record PackageGeometryOperation(string Mode, JsonElement? Geometry = null, IReadOnlyList<JsonElement>? Geometries = null)
{
    internal IReadOnlyList<JsonElement> Shapes => this.Geometry is { } shape ? [shape] : this.Geometries ?? [];
}
