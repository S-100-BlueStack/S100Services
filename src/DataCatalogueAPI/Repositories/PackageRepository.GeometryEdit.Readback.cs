using ArcGIS.Core.Data;
using DataCatalague.Api.Domain;

namespace DataCatalague.Api.Repositories;

public partial class PackageRepository
{
    internal static readonly EventId GeometryReadbackDiagnostic = new(4201, "GeometryPatchReadback");

    private void ValidateStagedShape(int field, string target, FeatureClassDefinition definition,
        EditShape prepared, EditShape stored) {
        var exact = SameShape(prepared, stored);
        var validNative = IsValidNative(stored.Shape);
        var matchesDestination = this.MatchesPreparedStorage(prepared, stored, definition);
        if (matchesDestination && validNative) { return; }

        var before = prepared.Shape;
        var after = stored.Shape;
        var targetReference = definition.GetSpatialReference();
        var preparedMatchesTargetReference = before.SpatialReference.IsEqual(targetReference);
        var storedMatchesTargetReference = after.SpatialReference.IsEqual(targetReference);
        var sameSpatialReference = before.SpatialReference.IsEqual(after.SpatialReference);
        var beforeVertices = Vertices(before).ToArray();
        var afterVertices = Vertices(after).ToArray();
        var sameVertexCount = beforeVertices.Length == afterVertices.Length;
        var vertexPairs = beforeVertices.Zip(afterVertices);
        var sameX = sameVertexCount && vertexPairs.All(pair => pair.First.X.Equals(pair.Second.X));
        var sameY = sameVertexCount && vertexPairs.All(pair => pair.First.Y.Equals(pair.Second.Y));
        var sameVertexZ = sameVertexCount && vertexPairs.All(pair => pair.First.HasZ == pair.Second.HasZ &&
            (!pair.First.HasZ || pair.First.Z.Equals(pair.Second.Z)));
        var precision = EditStoragePrecision.From(targetReference);
        var sameVertexM = sameVertexCount && vertexPairs.All(pair =>
            (pair.First.HasM ? pair.First.M : double.NaN).Equals(pair.Second.HasM ? pair.Second.M : double.NaN));

        this._logger.LogWarning(GeometryReadbackDiagnostic,
            "Geometry PATCH staged row rejected. Field: {Field}, Target: {Target}, TargetType: {TargetType}, " +
            "PreparedType: {PreparedType}, StoredType: {StoredType}, TargetHasZ: {TargetHasZ}, TargetHasM: {TargetHasM}, " +
            "PreparedHasZ: {PreparedHasZ}, StoredHasZ: {StoredHasZ}, PreparedHasM: {PreparedHasM}, StoredHasM: {StoredHasM}, " +
            "PreparedHasId: {PreparedHasId}, StoredHasId: {StoredHasId}, PreparedMatchesTargetSR: {PreparedMatchesTargetSR}, " +
            "StoredMatchesTargetSR: {StoredMatchesTargetSR}, SameSR: {SameSR}, SameVertexCount: {SameVertexCount}, " +
            "SameX: {SameX}, SameY: {SameY}, SameVertexZ: {SameVertexZ}, SameVertexM: {SameVertexM}, " +
            "PreparedNeutralDimensions: {PreparedNeutralDimensions}, StoredNeutralDimensions: {StoredNeutralDimensions}, " +
            "SamePartLayout: {SamePartLayout}, PreparedLinear: {PreparedLinear}, StoredLinear: {StoredLinear}, " +
            "TargetXYScale: {TargetXYScale}, PreparedXYScale: {PreparedXYScale}, StoredXYScale: {StoredXYScale}, " +
            "TargetXYResolution: {TargetXYResolution}, TargetZScale: {TargetZScale}, TargetZStep: {TargetZStep}, " +
            "MaxXSteps: {MaxXSteps}, MaxYSteps: {MaxYSteps}, MaxZSteps: {MaxZSteps}, " +
            "ExpectedXGrid: {ExpectedXGrid}, ExpectedYGrid: {ExpectedYGrid}, ExpectedZGrid: {ExpectedZGrid}, " +
            "StoredZMatchesZeroGrid: {StoredZMatchesZeroGrid}, MatchesDestination: {MatchesDestination}, " +
            "ExactContent: {ExactContent}, ValidNative: {ValidNative}.",
            PackageGeometryChange.Fields[field], target, definition.GetShapeType(), before.GeometryType, after.GeometryType,
            definition.HasZ(), definition.HasM(), before.HasZ, after.HasZ, before.HasM, after.HasM, before.HasID, after.HasID,
            preparedMatchesTargetReference, storedMatchesTargetReference, sameSpatialReference, sameVertexCount,
            sameX, sameY, sameVertexZ, sameVertexM, this.HasNeutralDimensions(before), this.HasNeutralDimensions(after, definition),
            SamePartLayout(prepared, stored), prepared.Linear, stored.Linear, targetReference.XYScale,
            before.SpatialReference.XYScale, after.SpatialReference.XYScale, targetReference.XYResolution,
            targetReference.ZScale, precision.Z.Step,
            sameVertexCount ? vertexPairs.Select(pair => precision.X.DifferenceInSteps(pair.First.X, pair.Second.X)).Max() : null,
            sameVertexCount ? vertexPairs.Select(pair => precision.Y.DifferenceInSteps(pair.First.Y, pair.Second.Y)).Max() : null,
            sameVertexCount && before.HasZ && after.HasZ ?
                vertexPairs.Select(pair => precision.Z.DifferenceInSteps(pair.First.Z, pair.Second.Z)).Max() : null,
            sameVertexCount && vertexPairs.All(pair => precision.X.IsExpectedNode(pair.First.X, pair.Second.X)),
            sameVertexCount && vertexPairs.All(pair => precision.Y.IsExpectedNode(pair.First.Y, pair.Second.Y)),
            sameVertexCount && before.HasZ && after.HasZ &&
                vertexPairs.All(pair => precision.Z.IsExpectedNode(pair.First.Z, pair.Second.Z)),
            after.HasZ && afterVertices.All(point => precision.Z.IsExpectedNode(0d, point.Z)), matchesDestination,
            exact, validNative);
        throw PackageGeometryEdit.InvalidGeometry();
    }
}
