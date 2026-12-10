using System.Collections.Immutable;
using System.Text.Json;
using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using S100FC.S840.FeatureTypes;

namespace DataCatalague.Api.Repositories;

public partial class PackageRepository
{
    private static readonly string[][] EditTables = [["point", "pointset", "curve", "surface"], ["point", "pointset"], ["curve"], ["surface"]];

    internal sealed record EditShape(Geometry Shape, JsonElement Json) {
        internal static EditShape From(Geometry shape) => new(shape, JsonSerializer.Deserialize<JsonElement>(shape.ToJson()));

        internal string Type => this.Shape switch {
            MapPoint => "point", Multipoint => "multipoint", Polyline => "polyline", Polygon => "polygon", _ => "other",
        };

        internal bool Linear => this.Json.ValueKind == JsonValueKind.Object &&
            !this.Json.TryGetProperty("curvePaths", out _) && !this.Json.TryGetProperty("curveRings", out _);

        internal int? Parts => this.Shape switch {
            MapPoint or Multipoint => 0,
            Multipart when this.Linear && this.Json.TryGetProperty(this.Shape is Polygon ? "rings" : "paths", out var parts) => parts.GetArrayLength(),
            _ => null,
        };

        internal int? Positions => this.Shape switch {
            MapPoint => 1,
            Multipoint points => points.PointCount,
            Multipart when this.Linear && this.Json.TryGetProperty(this.Shape is Polygon ? "rings" : "paths", out var parts) =>
                parts.EnumerateArray().Sum(part => part.GetArrayLength()),
            _ => null,
        };
    }

    internal sealed record EditGroup(string? PrimaryRef, string[] References, string[] PointRefs, EditShape[] Shapes,
        bool Replaceable) {
        internal PackageGeometrySummary Summary => new(this.Shapes.Length != 0, this.Shapes.Length,
            SumKnown(this.Shapes.Select(shape => shape.Parts)), SumKnown(this.Shapes.Select(shape => shape.Positions)),
            PackageGeometryChange.Types.Where(type => this.Shapes.Any(shape => shape.Type == type)).ToImmutableArray());

        internal int? Units => this.Summary.PartCount + this.Shapes.Count(shape => shape.Shape is MapPoint or Multipoint);

        internal bool? SameContent(EditGroup other) {
            if (this.References.Select(ReferenceIdentity).SequenceEqual(other.References.Select(ReferenceIdentity))) { return true; }
            if (this.Shapes.Length != other.Shapes.Length) { return false; }
            var unavailable = false;
            for (var index = 0; index < this.Shapes.Length; index++) {
                if (ReferenceIdentity(this.References[index]) == ReferenceIdentity(other.References[index])) { continue; }
                var same = SameShape(this.Shapes[index], other.Shapes[index]);
                if (same == false) { return false; }
                unavailable |= same is null;
            }
            return unavailable ? null : true;
        }

        internal static EditGroup Empty { get; } = new(null, [], [], [], true);
    }

    internal sealed record EditGeometry(EditGroup[] Groups) {
        internal string Aoi => this.Groups[0].PrimaryRef!;
        internal DetailedGeometry Details => new(this.Groups[1].PrimaryRef, this.Groups[2].PrimaryRef, this.Groups[3].PrimaryRef) {
            PointRefs = this.Groups[1].PointRefs.ToArray(),
        };

        internal PackageGeometryResponse Response() {
            var points = this.Groups[1].Shapes.Select(shape => shape.Json).ToArray();
            var curves = this.Groups[2].Shapes.SingleOrDefault()?.Json;
            var surfaces = this.Groups[3].Shapes.SingleOrDefault()?.Json;
            return new(this.Groups[0].Shapes.Single().Json,
                points.Length == 0 && curves is null && surfaces is null ? null : new(points, curves, surfaces));
        }

        internal PackageGeometryComplexityResponse Complexity() {
            var positions = SumKnown(this.Groups.Select(group => group.Summary.PositionCount));
            var units = SumKnown(this.Groups.Select(group => group.Units));
            var over = KnownLowerBound(this.Groups.Select(group => group.Summary.PositionCount)) > GeometryEditCount.MaximumPositions ||
                KnownLowerBound(this.Groups.Select(group => group.Units)) > GeometryEditCount.MaximumUnits;
            return new(positions, units, over ? "overLimit" : positions is null || units is null ? "unknown" : "withinLimit");
        }
    }

    internal sealed record GeometryEditResult(EditGeometry Geometry, PackageGeometryChange? Change, string[] Allocated, bool NativeCommitted);

    internal sealed class GeometryNativeOutcomeException(string[] allocated) : Exception {
        internal string[] Allocated { get; } = allocated;
    }

    internal (EditGeometry Current, EditGeometry? Original) ReadGeometryEdit(PackageState state, PackageState? original,
        CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var connector = this.createGeodatabase();
        var cache = new Dictionary<(int Field, string Reference), (EditShape Shape, bool Replaceable)>();
        var current = Read(state);
        if (original is null) { return (current, null); }
        try {
            return (current, Read(original));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArcGIS.Core.Data.Exceptions.GeodatabaseException or
            ArcGIS.Core.Geometry.Exceptions.GeometryException or JsonException) {
            token.ThrowIfCancellationRequested();
            this._logger.LogWarning("Original package geometry is unavailable. PackageId: {PackageId}, ErrorType: {ErrorType}.",
                state.Id?.Value, exception.GetType().Name);
            return (current, null);
        }

        EditGeometry Read(PackageState captured) {
            var details = captured.DetailedGeometry;
            if (string.IsNullOrWhiteSpace(captured.GeometryRef)) { throw new InvalidOperationException("The coverage reference is missing."); }
            if (details is not null && details.PointRefs is null) { throw new InvalidOperationException("The point references are missing."); }
            var points = details?.PointRefs.ToArray() ?? [];
            var alias = details?.PointRef;
            if (points.Length > 0 && alias is not null && (points.Length != 1 ||
                ReferenceIdentity(points[0]) != ReferenceIdentity(alias))) {
                throw new InvalidOperationException("The point reference alias is inconsistent.");
            }
            var pointRefs = points.Length > 0 ? points : Optional(alias);
            return new([
                ReadGroup(0, captured.GeometryRef, [captured.GeometryRef], []),
                ReadGroup(1, alias, pointRefs, points),
                ReadGroup(2, details?.CurveRef, Optional(details?.CurveRef), []),
                ReadGroup(3, details?.SurfaceRef, Optional(details?.SurfaceRef), []),
            ]);
        }

        EditGroup ReadGroup(int field, string? primary, string[] references, string[] pointRefs) {
            if (references.Any(string.IsNullOrWhiteSpace) ||
                references.Select(ReferenceIdentity).Distinct().Count() != references.Length) {
                throw new InvalidOperationException("Geometry references are inconsistent.");
            }
            var shapes = new EditShape[references.Length];
            var replaceable = true;
            for (var index = 0; index < references.Length; index++) {
                token.ThrowIfCancellationRequested();
                var reference = references[index];
                var key = (field, ReferenceIdentity(reference));
                if (!cache.TryGetValue(key, out var stored)) {
                    var shape = EditShape.From(this.ReadStoredShape(connector, reference, Code(field), token, EditTables[field])!);
                    var table = reference[..reference.IndexOf("::", StringComparison.Ordinal)].ToLowerInvariant();
                    stored = (shape, this.CanRoundTrip(table, field, shape));
                    cache.Add(key, stored);
                }
                shapes[index] = stored.Shape;
                replaceable &= stored.Replaceable;
            }
            return new(primary, references, pointRefs, shapes, replaceable);
        }
    }

    internal static bool ValidCoverage(EditGroup group) =>
        group.Shapes.Length == 1 && group.Shapes[0].Shape is Polygon polygon && IsValidNative(polygon);

    private bool CanRoundTrip(string table, int field, EditShape stored) {
        if (!FieldShape(field, stored.Shape) || !stored.Linear || stored.Positions is null ||
            stored.Positions > GeometryEditCount.MaximumPositions || stored.Parts > GeometryEditCount.MaximumUnits ||
            !IsValidNative(stored.Shape)) { return false; }
        var definition = this._featureClassDefinitions[table];
        if (definition.HasZ() != stored.Shape.HasZ || definition.HasM() != stored.Shape.HasM ||
            !this.HasNeutralDimensions(stored.Shape, definition)) { return false; }
        try {
            var wgs84 = SpatialReferences.WGS84;
            var display = ProjectPackageGeometry(MatchDimensions(stored.Shape, false, false), wgs84, Code(field));
            var displayJson = EditShape.From(display).Json;
            var xy = displayJson.EnumerateObject()
                .Where(property => property.Name is "x" or "y" or "points" or "paths" or "rings")
                .ToDictionary(property => property.Name, property => property.Value);
            xy.Add("spatialReference", JsonSerializer.SerializeToElement(new { wkid = 4326 }));
            PackageGeometryEdit.ValidateShape(JsonSerializer.SerializeToElement(xy), field);
            var roundTrip = Prepare(display, definition, field);
            return this.MatchesPreparedStorage(EditShape.From(roundTrip), stored, definition);
        }
        catch (Exception exception) when (exception is InvalidDataException or PackageGeometryEditException or
            ArcGIS.Core.Geometry.Exceptions.GeometryException or ArgumentException) {
            return false;
        }
    }

    private static bool IsValidNative(Geometry shape) {
        try {
            PackageCreationGeometryValidation.ValidateNative(shape, "Package geometry");
            return shape is not Polyline line || GeometryEngine.Instance.IsSimpleAsFeature(line);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or
            ArcGIS.Core.Geometry.Exceptions.GeometryException or ArgumentException) { return false; }
    }

    private static bool FieldShape(int field, Geometry geometry) => field switch {
        1 => geometry is MapPoint or Multipoint,
        2 => geometry is Polyline,
        _ => geometry is Polygon,
    };

    private static bool? SameShape(EditShape first, EditShape second) {
        if (first.Type != second.Type || first.Shape.HasZ != second.Shape.HasZ ||
            first.Shape.HasM != second.Shape.HasM || first.Shape.HasID != second.Shape.HasID ||
            !first.Shape.SpatialReference.IsEqual(second.Shape.SpatialReference)) { return false; }
        if (first.Linear != second.Linear) { return false; }
        // A native vertex comparison avoids relying on the precision of the JSON
        // serializer. Curve control parameters and vertex IDs require separate
        // proof, so unrelated references with those values remain uncomparable.
        if (first.Type == "other" || !first.Linear || first.Shape.HasID) { return null; }
        if (first.Parts is null || second.Parts is null) { return null; }
        if (!SamePartLayout(first, second)) { return false; }
        return Vertices(first.Shape).Select(ExactVertex).SequenceEqual(Vertices(second.Shape).Select(ExactVertex));

        static (double X, double Y, bool HasZ, double Z, double M) ExactVertex(MapPoint point) =>
            (point.X, point.Y, point.HasZ, point.HasZ ? point.Z : 0d, point.HasM ? point.M : double.NaN);
    }

    private static IEnumerable<MapPoint> Vertices(Geometry shape) => shape switch {
        MapPoint point => [point], Multipoint multipoint => multipoint.Points, Multipart multipart => multipart.Points, _ => [],
    };

    private static string ReferenceIdentity(string reference) {
        var parts = reference.Split("::", StringSplitOptions.None);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var id) || id == Guid.Empty) {
            throw new InvalidOperationException("The geometry reference is invalid.");
        }
        return $"{parts[0].ToUpperInvariant()}::{id:N}";
    }

    private static string[] Optional(string? reference) => reference is null ? [] : [reference];

    private static string Code(int field) => field == 0 ? nameof(PackageCoverage) : nameof(PackageDetailedGeometry);

    private static int? SumKnown(IEnumerable<int?> values) {
        int total = 0;
        foreach (var value in values) {
            if (!value.HasValue) { return null; }
            total = checked(total + value.Value);
        }
        return total;
    }

    private static long KnownLowerBound(IEnumerable<int?> values) => values.Sum(value => (long)(value ?? 0));

    private static Geometry Prepare(Geometry shape, FeatureClassDefinition definition, int field) {
        var projected = ProjectPackageGeometry(shape, definition.GetSpatialReference(), Code(field));
        if (projected.GeometryType != definition.GetShapeType() || !FieldShape(field, projected) ||
            !IsValidNative(projected)) { throw PackageGeometryEdit.InvalidGeometry(); }
        var compatible = MatchDimensions(projected, definition.HasZ(), definition.HasM());
        // Projection and dimension matching must keep the original ordered
        // part layout and vertex count. Readback then checks the exact target vertices.
        var before = EditShape.From(shape);
        var after = EditShape.From(compatible);
        if (!after.Linear || before.Positions != after.Positions || before.Parts != after.Parts ||
            !SamePartLayout(before, after)) { throw PackageGeometryEdit.InvalidGeometry(); }
        return compatible;
    }

    private static bool SamePartLayout(EditShape first, EditShape second) {
        if (first.Shape is not Multipart) { return true; }
        var key = first.Shape is Polygon ? "rings" : "paths";
        return first.Json.TryGetProperty(key, out var a) && second.Json.TryGetProperty(key, out var b) &&
            a.EnumerateArray().Select(part => part.GetArrayLength())
                .SequenceEqual(b.EnumerateArray().Select(part => part.GetArrayLength()));
    }
}
