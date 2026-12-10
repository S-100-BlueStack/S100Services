using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using S100FC.S840.FeatureTypes;

namespace DataCatalague.Api.Repositories;

public partial class PackageRepository
{
    /// <summary>Resolves only the references captured from one package state; call on the ArcGIS dispatcher.</summary>
    internal (string Aoi, IReadOnlyList<string> Points, string? Curves, string? Surfaces) ReadPackageGeometry(PackageState state, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        using var connector = this.createGeodatabase();
        return this.ReadPackageGeometry(connector, state, true, cancellationToken);
    }

    /// <summary>Hydrates only the selected page in one dispatcher action and geodatabase scope.</summary>
    internal IReadOnlyList<(string Aoi, IReadOnlyList<string> Points, string? Curves, string? Surfaces)> ReadPackageGeometries(IReadOnlyList<PackageState> states, bool includeDetails, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (states.Count == 0) { return []; }
        using var connector = this.createGeodatabase();
        return states.Select(state => this.ReadPackageGeometry(connector, state, includeDetails, cancellationToken)).ToArray();
    }

    private (string Aoi, IReadOnlyList<string> Points, string? Curves, string? Surfaces) ReadPackageGeometry(Geodatabase connector, PackageState state, bool includeDetails, CancellationToken cancellationToken) {
        var aoi = ReadAoi(connector, state, cancellationToken);
        var points = new List<string>();
        string? curves = null, surfaces = null;
        if (includeDetails && state.DetailedGeometry is { } details) {
            // Older events may have only PointRef; PointRefs also includes it in current events.
            IEnumerable<string> references = details.PointRefs.Count > 0 ? details.PointRefs : details.PointRef is { } point ? [point] : [];
            foreach (var reference in references.Distinct(StringComparer.OrdinalIgnoreCase)) {
                points.Add(ReadStoredGeometry(connector, reference, nameof(PackageDetailedGeometry), cancellationToken, "point", "pointset")!);
            }
            curves = ReadStoredGeometry(connector, details.CurveRef, nameof(PackageDetailedGeometry), cancellationToken, "curve");
            surfaces = ReadStoredGeometry(connector, details.SurfaceRef, nameof(PackageDetailedGeometry), cancellationToken, "surface");
        }
        cancellationToken.ThrowIfCancellationRequested();
        return (aoi, points, curves, surfaces);
    }

    /// <summary>Reads only one captured package's current AOI; call on the ArcGIS dispatcher.</summary>
    internal string ReadPackageAoi(PackageState state, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        using var connector = this.createGeodatabase();
        return ReadAoi(connector, state, cancellationToken);
    }

    private string ReadAoi(Geodatabase connector, PackageState state, CancellationToken cancellationToken) {
        // Every created package requires an AOI. Missing event references are a data
        // integrity failure, not a successful response containing two null geometries.
        if (string.IsNullOrWhiteSpace(state.GeometryRef)) {
            throw new InvalidOperationException($"Package '{state.Id}' has no AOI reference.");
        }
        return ReadStoredGeometry(connector, state.GeometryRef, nameof(PackageCoverage), cancellationToken, "point", "pointset", "curve", "surface")!;
    }

    private string? ReadStoredGeometry(Geodatabase connector, string? reference, string code, CancellationToken cancellationToken, params string[] allowedClasses) {
        return this.ReadStoredShape(connector, reference, code, cancellationToken, allowedClasses)?.ToJson();
    }

    private Geometry? ReadStoredShape(Geodatabase connector, string? reference, string code, CancellationToken cancellationToken, params string[] allowedClasses) {
        cancellationToken.ThrowIfCancellationRequested();
        if (reference is null) { return null; }
        var parts = reference.Split("::", StringSplitOptions.None);
        if (parts.Length != 2 || !allowedClasses.Contains(parts[0], StringComparer.OrdinalIgnoreCase)
            || !Guid.TryParse(parts[1], out var globalId) || globalId == Guid.Empty
            || !this._featureClassDefinitions.TryGetValue(parts[0].ToLowerInvariant(), out var storedDefinition)) {
            throw new InvalidOperationException($"Invalid package geometry reference '{reference}'.");
        }
        using var featureClass = connector.OpenDataset<FeatureClass>(storedDefinition.GetName());
        using var definition = featureClass.GetDefinition();
        var filter = new QueryFilter {
            // Only a parsed GUID and server-owned field/code names enter this expression.
            WhereClause = $"{definition.GetGlobalIDField()} = '{globalId.ToString("B").ToUpperInvariant()}' AND code = '{code}'",
            SubFields = definition.GetShapeField(),
        };
        using var cursor = featureClass.Search(filter, false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!cursor.MoveNext()) { throw new InvalidOperationException($"Referenced package geometry '{reference}' is missing."); }
        using var feature = (Feature)cursor.Current;
        var shape = feature.GetShape();
        if (shape is null || shape.IsEmpty || shape.SpatialReference is null || shape.SpatialReference.IsUnknown) {
            throw new InvalidOperationException($"Referenced package geometry '{reference}' is empty or has no known spatial reference.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        return shape;
    }
}
