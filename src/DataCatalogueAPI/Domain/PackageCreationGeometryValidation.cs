using ArcGIS.Core.Geometry;
using ArcGIS.Core.Geometry.Exceptions;
using System.Text.Json;

namespace DataCatalague.Api.Domain;

/// <summary>Validates creation geometry without changing its topology or coordinate order.</summary>
internal static class PackageCreationGeometryValidation
{
    // This part also runs through MVC and Validator.TryValidateObject, before native dispatch.
    internal static string? GetJsonError(string json, string name, params string[] coordinateProperties) {
        if (string.IsNullOrWhiteSpace(json)) { return $"{name} must not be blank."; }
        try {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("spatialReference", out var sr) || sr.ValueKind != JsonValueKind.Object
                || !(sr.TryGetProperty("wkid", out var wkid) && wkid.ValueKind == JsonValueKind.Number && wkid.TryGetInt32(out var id) && id > 0
                    || sr.TryGetProperty("wkt", out var wkt) && wkt.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(wkt.GetString()))) {
                return $"{name} must be Esri geometry JSON with an explicit spatialReference (wkid or wkt).";
            }
            foreach (var property in coordinateProperties) {
                if (!root.TryGetProperty(property, out var coordinates)) { continue; }
                if (coordinates.ValueKind != JsonValueKind.Array || coordinates.GetArrayLength() == 0 || !HasFiniteNumbers(coordinates)) {
                    return $"{name}.{property} must contain nonempty, finite coordinates.";
                }
                // Curved segments have their own Esri JSON structure; leave segment
                // interpretation to the native parser rather than linearizing them.
                if ((property == "points" && !coordinates.EnumerateArray().All(IsPosition))
                    || (property is "rings" or "paths") && !coordinates.EnumerateArray().All(part =>
                        part.ValueKind == JsonValueKind.Array && part.GetArrayLength() >= (property == "rings" ? 4 : 2)
                        && part.EnumerateArray().All(IsPosition)
                        && (property != "rings" || SameXY(part[0], part[part.GetArrayLength() - 1])))) {
                    return $"{name}.{property} contains invalid positions or parts.";
                }
                return null;
            }
            return $"{name} must contain {string.Join(" or ", coordinateProperties)}.";
        }
        catch (System.Text.Json.JsonException) {
            return $"{name} must contain valid Esri geometry JSON.";
        }
    }

    private static bool IsPosition(JsonElement position) => position.ValueKind == JsonValueKind.Array
        && position.GetArrayLength() >= 2 && position[0].ValueKind == JsonValueKind.Number && position[1].ValueKind == JsonValueKind.Number
        && position[0].TryGetDouble(out var x) && double.IsFinite(x) && position[1].TryGetDouble(out var y) && double.IsFinite(y)
        && position.EnumerateArray().Skip(2).All(ordinate => ordinate.ValueKind == JsonValueKind.Null
            || ordinate.ValueKind == JsonValueKind.Number && ordinate.TryGetDouble(out var value) && double.IsFinite(value));

    private static bool SameXY(JsonElement first, JsonElement last) => first[0].GetDouble() == last[0].GetDouble() && first[1].GetDouble() == last[1].GetDouble();

    private static bool HasFiniteNumbers(JsonElement element) => element.ValueKind switch {
        JsonValueKind.Number => element.TryGetDouble(out var number) && double.IsFinite(number),
        JsonValueKind.Array => element.EnumerateArray().All(HasFiniteNumbers),
        JsonValueKind.Object => element.EnumerateObject().All(property => HasFiniteNumbers(property.Value)),
        _ => true,
    };

    internal static T Parse<T>(string json, string name, Func<string, T> parse, params string[] coordinateProperties) where T : Geometry {
        if (GetJsonError(json, name, coordinateProperties) is { } error) { throw new InvalidDataException(error); }
        try {
            var geometry = parse(json);
            ValidateNative(geometry, name);
            return geometry;
        }
        // ArcGIS.Core.Geometry.Exceptions.JsonException derives from GeometryException.
        catch (Exception exception) when (exception is GeometryException or ArgumentException or System.Text.Json.JsonException) {
            throw new InvalidDataException($"{name} is not valid Esri geometry JSON.", exception);
        }
    }

    // Run only on the existing ArcGIS dispatcher. A valid source geometry can
    // still become unusable when projected into the destination reference.
    internal static void ValidateCoordinates(Geometry geometry, string name) {
        if (geometry.IsEmpty || geometry.SpatialReference is null || geometry.SpatialReference.IsUnknown) {
            throw new InvalidDataException($"{name} must be nonempty and have a known spatial reference.");
        }
        var extent = geometry.Extent;
        if (!double.IsFinite(extent.XMin) || !double.IsFinite(extent.YMin) || !double.IsFinite(extent.XMax) || !double.IsFinite(extent.YMax)) {
            throw new InvalidDataException($"{name} must have finite coordinates.");
        }
        IEnumerable<MapPoint> points = geometry switch {
            MapPoint point => [point],
            Multipoint multipoint => multipoint.Points,
            Multipart multipart => multipart.Points,
            _ => throw new InvalidOperationException($"Unsupported package geometry type '{geometry.GeometryType}'."),
        };
        if (points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y))) {
            throw new InvalidDataException($"{name} must have finite coordinates.");
        }
    }

    internal static void ValidateNative(Geometry geometry, string name) {
        ValidateCoordinates(geometry, name);
        if (geometry is Polygon polygon && (!double.IsFinite(polygon.Area) || polygon.Area <= 0 || !GeometryEngine.Instance.IsSimpleAsFeature(polygon))) {
            throw new InvalidDataException($"{name} must be a simple polygon with positive coverage.");
        }
        if (geometry is Polyline line && (!double.IsFinite(line.Length) || line.Length <= 0)) {
            throw new InvalidDataException($"{name} must have positive length.");
        }
    }
}
