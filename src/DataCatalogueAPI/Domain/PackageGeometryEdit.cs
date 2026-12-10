using System.Text.Json;

namespace DataCatalague.Api.Domain;

internal sealed class PackageGeometryEditException(string reason, int status = 400, string? field = null) : Exception(reason)
{
    internal string Reason { get; } = reason;
    internal int Status { get; } = status;
    internal string? Field { get; } = field;
}

internal readonly record struct GeometryEditCount(int Positions, int Units)
{
    internal const int MaximumPositions = 150_000;
    internal const int MaximumUnits = 10_000;
    internal bool OverLimit => this.Positions > MaximumPositions || this.Units > MaximumUnits;

    public static GeometryEditCount operator +(GeometryEditCount a, GeometryEditCount b) =>
        new(checked(a.Positions + b.Positions), checked(a.Units + b.Units));
}

internal static class PackageGeometryEdit
{
    internal static PackageGeometryEditException InvalidRequest() => new("invalidGeometryRequest");
    internal static PackageGeometryEditException InvalidGeometry() => new("invalidGeometry");
    internal static PackageGeometryEditException LimitExceeded() => new("geometryLimitExceeded");

    internal static Dictionary<string, JsonElement> Object(JsonElement value) {
        if (value.ValueKind != JsonValueKind.Object) { throw InvalidRequest(); }
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in value.EnumerateObject()) {
            if (!names.Add(member.Name)) { throw InvalidRequest(); }
            result.Add(member.Name, member.Value);
        }
        return result;
    }

    internal static GeometryEditCount ValidateShape(JsonElement shape, int field) {
        var properties = Object(shape);
        if (!properties.Remove("spatialReference", out var sr)) { throw InvalidGeometry(); }
        var spatial = Object(sr);
        if (spatial.Count != 1 || !spatial.TryGetValue("wkid", out var wkid) ||
            wkid.ValueKind != JsonValueKind.Number || !wkid.TryGetInt32(out var id) || id != 4326) {
            throw InvalidGeometry();
        }
        foreach (var dimension in new[] { "hasZ", "hasM" }) {
            if (properties.Remove(dimension, out var flag) && flag.ValueKind != JsonValueKind.False) {
                throw InvalidGeometry();
            }
        }
        if (field == 1 && properties.Count == 2 && properties.TryGetValue("x", out var x) &&
            properties.TryGetValue("y", out var y)) {
            _ = Coordinate(x, 180);
            _ = Coordinate(y, 90);
            return new(1, 1);
        }
        var member = field switch { 1 => "points", 2 => "paths", _ => "rings" };
        if (properties.Count != 1 || !properties.TryGetValue(member, out var parts) ||
            parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() == 0) { throw InvalidGeometry(); }
        if (field == 1) {
            if (parts.GetArrayLength() > GeometryEditCount.MaximumPositions) { throw LimitExceeded(); }
            foreach (var position in parts.EnumerateArray()) { _ = Position(position); }
            return new(parts.GetArrayLength(), 1);
        }
        var polygon = field != 2;
        var count = new GeometryEditCount(0, parts.GetArrayLength());
        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        foreach (var part in parts.EnumerateArray()) {
            if (part.ValueKind != JsonValueKind.Array || part.GetArrayLength() < (polygon ? 4 : 2)) { throw InvalidGeometry(); }
            count += new GeometryEditCount(part.GetArrayLength(), 0);
            if (count.OverLimit) { throw LimitExceeded(); }
            var first = Position(part[0]);
            var previous = first;
            var hasLength = false;
            double twiceArea = 0;
            foreach (var item in part.EnumerateArray()) {
                var point = Position(item);
                minX = Math.Min(minX, point.X);
                maxX = Math.Max(maxX, point.X);
                if (Math.Abs(previous.X - point.X) >= 180 || maxX - minX >= 180) { throw InvalidGeometry(); }
                hasLength |= previous != point;
                twiceArea += (previous.X - first.X) * (point.Y - first.Y) - (point.X - first.X) * (previous.Y - first.Y);
                previous = point;
            }
            if (!hasLength || polygon && (first != previous || twiceArea == 0)) { throw InvalidGeometry(); }
        }
        return count;
    }

    private static (double X, double Y) Position(JsonElement value) {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2) { throw InvalidGeometry(); }
        return (Coordinate(value[0], 180), Coordinate(value[1], 90));
    }

    private static double Coordinate(JsonElement value, int bound) {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) ||
            !double.IsFinite(number) || Math.Abs(number) > bound) { throw InvalidGeometry(); }
        return number;
    }
}

// Stage notifications are supplied explicitly by deterministic tests and are
// absent from the controller path.
internal enum GeometryEditStage
{
    BeforeNativeWrite,
    RowStaged,
    BeforeNativeCommit,
    NativeCommitReturned,
    BeforeAppend,
    BeforeNoOpCheck,
    AppendCommitted,
}
