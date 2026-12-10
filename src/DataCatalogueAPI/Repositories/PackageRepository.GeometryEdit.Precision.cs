using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;

namespace DataCatalague.Api.Repositories;

public partial class PackageRepository
{
    private readonly record struct EditStoragePrecision(
        GeometryStorageGrid X, GeometryStorageGrid Y, GeometryStorageGrid Z)
    {
        internal static EditStoragePrecision From(SpatialReference spatialReference) => new(
            new(spatialReference.FalseX, spatialReference.XYScale),
            new(spatialReference.FalseY, spatialReference.XYScale),
            new(spatialReference.FalseZ, spatialReference.ZScale));
    }

    private bool HasLocalStorageGrid() {
        var path = this._options.Value.Geodatabase;
        return !path.Contains("://", StringComparison.Ordinal) &&
            Path.GetExtension(path).ToLowerInvariant() is ".geodatabase" or ".gdb";
    }

    private bool MatchesPreparedStorage(EditShape prepared, EditShape stored, FeatureClassDefinition definition) {
        var before = prepared.Shape;
        var after = stored.Shape;
        var destination = definition.GetSpatialReference();
        if (before.GeometryType != definition.GetShapeType() || after.GeometryType != before.GeometryType ||
            before.HasZ != definition.HasZ() || after.HasZ != before.HasZ ||
            before.HasM != definition.HasM() || after.HasM != before.HasM ||
            before.HasID || after.HasID || !prepared.Linear || !stored.Linear ||
            prepared.Parts is null || stored.Parts is null || !SamePartLayout(prepared, stored) ||
            !before.SpatialReference.IsEqual(destination) || !after.SpatialReference.IsEqual(destination)) {
            return false;
        }
        if (SameShape(prepared, stored) == true) { return true; }

        // Even equivalent coordinate systems may have different grid metadata.
        // The class definition, not the input JSON, determines the storage grid.
        var precision = EditStoragePrecision.From(destination);
        if (!this.HasLocalStorageGrid()) { return false; }

        using var preparedVertices = Vertices(before).GetEnumerator();
        using var storedVertices = Vertices(after).GetEnumerator();
        while (preparedVertices.MoveNext()) {
            if (!storedVertices.MoveNext()) { return false; }
            var input = preparedVertices.Current;
            var result = storedVertices.Current;
            if (input.HasZ != result.HasZ || input.HasID || result.HasID ||
                !MatchOrdinate(precision.X, input.X, result.X) ||
                !MatchOrdinate(precision.Y, input.Y, result.Y) ||
                (input.HasZ && !input.Z.Equals(result.Z) &&
                    (input.Z != 0d || !precision.Z.IsExpectedNode(0d, result.Z))) ||
                !Measure(input).Equals(Measure(result))) {
                return false;
            }
        }
        return !storedVertices.MoveNext();

        static bool MatchOrdinate(GeometryStorageGrid grid, double source, double result) =>
            source.Equals(result) || grid.IsExpectedNode(source, result);

        static double Measure(MapPoint point) => point.HasM ? point.M : double.NaN;
    }

    private bool HasNeutralDimensions(Geometry shape, FeatureClassDefinition? definition = null) {
        if (shape.HasID) { return false; }

        GeometryStorageGrid? zGrid = null;
        if (shape.HasZ && definition is not null && definition.HasZ() && this.HasLocalStorageGrid()) {
            var destination = definition.GetSpatialReference();
            if (shape.SpatialReference.IsEqual(destination)) {
                zGrid = EditStoragePrecision.From(destination).Z;
            }
        }

        return Vertices(shape).All(point => !point.HasID &&
            (!shape.HasZ || point.HasZ && (point.Z == 0d || zGrid?.IsExpectedNode(0d, point.Z) == true)) &&
            (!shape.HasM || !point.HasM || double.IsNaN(point.M)));
    }
}
