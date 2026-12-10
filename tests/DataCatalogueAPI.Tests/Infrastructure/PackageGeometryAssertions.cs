using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using System.Text.Json;

namespace DataCatalogue.Api.Tests.Infrastructure;

// These assertions run on the native dispatcher. Topological equality uses the
// destination spatial reference's native tolerance, not vertex ordering or JSON text.
internal static class PackageGeometryAssertions
{
    internal static void SuppliedCoverage(PackageGeometryResponse stored, string supplied) {
        var actual = PolygonBuilderEx.FromJson(stored.Aoi!.Value.GetRawText());
        var expected = GeometryEngine.Instance.Project(PolygonBuilderEx.FromJson(supplied), actual.SpatialReference);
        Assert.True(actual.Area > 0);
        Assert.True(GeometryEngine.Instance.Equals(expected, actual), "Stored coverage differs from the supplied polygon after projection.");
    }

    internal static void CalculatedCoverage(PackageGeometryResponse stored, PackageGeometry source) {
        var actual = PolygonBuilderEx.FromJson(stored.Aoi!.Value.GetRawText());
        var sr = actual.SpatialReference;
        // Independent expectation from original source groups, not their stored
        // feature-class projections or the AOI returned by the API.
        var extents = SourceGroups(source).Select(geometry => GeometryEngine.Instance.Project(geometry, sr).Extent).ToArray();
        var fallback = GeometryEngine.Instance.Project(PolygonBuilderEx.FromJson(source.Aoi), sr).Extent;
        var xmin = extents.Min(extent => extent.XMin);
        var ymin = extents.Min(extent => extent.YMin);
        var xmax = extents.Max(extent => extent.XMax);
        var ymax = extents.Max(extent => extent.YMax);
        if (xmin == xmax) { xmin = Math.Min(xmin, fallback.XMin); xmax = Math.Max(xmax, fallback.XMax); }
        if (ymin == ymax) { ymin = Math.Min(ymin, fallback.YMin); ymax = Math.Max(ymax, fallback.YMax); }
        var expected = PolygonBuilderEx.CreatePolygon(EnvelopeBuilderEx.CreateEnvelope(xmin, ymin, xmax, ymax, sr));
        Assert.True(actual.Area > 0 && actual.Extent.Width > 0 && actual.Extent.Height > 0);
        Assert.True(GeometryEngine.Instance.Equals(expected, actual), "Stored AOI differs from the legacy post-projection envelope and collapsed-axis fallback.");
    }

    internal static void OrderedPoints(PackageGeometryResponse stored, PackageGeometry source) {
        var details = Assert.IsType<PackageDetailedGeometryResponse>(stored.DetailedGeometry);
        var expected = source.Points is null ? Array.Empty<MapPoint>() : MultipointBuilderEx.FromJson(source.Points).Points.ToArray();
        var actual = details.Points.SelectMany(ReadPoints).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (var index = 0; index < expected.Length; index++) {
            var projected = GeometryEngine.Instance.Project(expected[index], actual[index].SpatialReference);
            Assert.True(GeometryEngine.Instance.Equals(projected, actual[index]), $"Point member {index} is missing, reordered or changed.");
        }
        Assert.Equal(source.Curves is not null, details.Curves.HasValue);
        Assert.Equal(source.Surfaces is not null, details.Surfaces.HasValue);
    }

    private static IEnumerable<MapPoint> ReadPoints(JsonElement point) {
        if (point.TryGetProperty("points", out _)) { return MultipointBuilderEx.FromJson(point.GetRawText()).Points; }
        // Individual point rows and multipoint rows use the same comparison path.
        var json = JsonSerializer.Serialize(new {
            points = new[] { new[] { point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble() } },
            spatialReference = point.GetProperty("spatialReference"),
        });
        return MultipointBuilderEx.FromJson(json).Points;
    }

    private static IEnumerable<Geometry> SourceGroups(PackageGeometry source) {
        if (source.Points is not null) { yield return MultipointBuilderEx.FromJson(source.Points); }
        if (source.Curves is not null) { yield return PolylineBuilderEx.FromJson(source.Curves); }
        if (source.Surfaces is not null) { yield return PolygonBuilderEx.FromJson(source.Surfaces); }
    }
}
