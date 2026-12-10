using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using System.Diagnostics;
using S100FC;
using S100FC.S840.FeatureTypes;

namespace DataCatalague.Api.Repositories;

public partial class DispatchRepository
{
    /// <summary>Stores a projected workspace polygon in a geodatabase transaction.</summary>
    public string AddWorkspaceAOI(Polygon polygon, string pipelineId, string displayName, CancellationToken cancellationToken) {
        using var connector = this.createGeodatabase();
        using var fc = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = fc.GetDefinition();
        var spatialReference = definition.GetSpatialReference();
        if (spatialReference is null || spatialReference.IsUnknown) { throw new InvalidOperationException("Workspace coverage requires a known spatial reference."); }
        var projected = GeometryEngine.Instance.Project(polygon, spatialReference);
        if (projected.IsEmpty) { throw new InvalidDataException("Workspace geometry is empty after projection."); }
        var compatible = PackageRepository.MatchDimensions(projected, definition.HasZ(), definition.HasM());
        string? reference = null;
        connector.ApplyEdits(() => {
            cancellationToken.ThrowIfCancellationRequested();
            using var buffer = fc.CreateRowBuffer();
            buffer["ps"] = "S-840";
            buffer["code"] = nameof(WorkspaceCoverage);
            buffer["attributebindings"] = new WorkspaceCoverage { pipelineId = pipelineId, displayName = displayName }.Flatten();
            buffer[definition.GetShapeField()] = compatible;
            buffer[WorkspaceOwnerField] = DBNull.Value;
            using var row = fc.CreateRow(buffer);
            reference = $"{fc.GetName().Split('.')[^1]}::{row.GetGlobalID():B}";
        });
        return reference!;
    }

    /// <summary>Reads the workspace polygon addressed by its stored coverage reference.</summary>
    public Polygon GetWorkspaceGeometry(string reference, CancellationToken cancellationToken) =>
        this.GetWorkspaceGeometries([reference], cancellationToken)[0];

    /// <summary>Reads multiple workspace polygons while retaining one ArcGIS read scope.</summary>
    internal IReadOnlyList<Polygon> GetWorkspaceGeometries(IReadOnlyList<string> references, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(references);
        cancellationToken.ThrowIfCancellationRequested();
        if (references.Count == 0) { return []; }

        // Geometry and feature class handles must remain on the calling ArcGIS dispatcher thread.
        using var connector = this.createGeodatabase();
        using var fc = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = fc.GetDefinition();
        var globalIdField = definition.GetGlobalIDField();
        var geometries = new Polygon[references.Count];
        for (var index = 0; index < references.Count; index++) {
            cancellationToken.ThrowIfCancellationRequested();
            geometries[index] = ReadCoverage(fc, globalIdField, references[index], cancellationToken, null, out _, out _);
        }
        return geometries;
    }

    /// <summary>Reads independent workspace references within one feature-class scope.</summary>
    internal IReadOnlyList<WorkspaceGeometryReadResult> ReadWorkspaceGeometryBatch(
        IReadOnlyList<WorkspaceGeometryRead> reads, out double scopeOpenMs) {
        scopeOpenMs = 0;
        if (reads.Count == 0) { return []; }
        var setup = Stopwatch.StartNew();
        using var connector = this.createGeodatabase();
        using var fc = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = fc.GetDefinition();
        var globalIdField = definition.GetGlobalIDField();
        scopeOpenMs = setup.Elapsed.TotalMilliseconds;

        var results = new WorkspaceGeometryReadResult[reads.Count];
        for (var index = 0; index < reads.Count; index++) {
            var read = reads[index];
            var timer = Stopwatch.StartNew();
            try {
                read.CancellationToken.ThrowIfCancellationRequested();
                var polygon = ReadCoverage(fc, globalIdField, read.Reference, read.CancellationToken,
                    read.OwnerPipelineId, out var owner, out var ownerError, read.IncludeOwner);
                results[index] = new(polygon, timer.Elapsed.TotalMilliseconds, null, owner, ownerError);
            }
            catch (Exception exception) {
                // A missing or canceled Workspace must not fail a different HTTP request.
                results[index] = new(null, timer.Elapsed.TotalMilliseconds, exception);
            }
        }
        return results;
    }

    /// <summary>Removes unreferenced geometry after a failed workspace event write.</summary>
    public void DeleteWorkspaceGeometry(string reference) {
        var id = ParseWorkspaceReference(reference);
        using var connector = this.createGeodatabase();
        using var fc = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = fc.GetDefinition();
        connector.ApplyEdits(() => {
            using var cursor = fc.Search(new QueryFilter { WhereClause = $"{definition.GetGlobalIDField()} = '{id.ToString("B").ToUpperInvariant()}' AND code = '{nameof(WorkspaceCoverage)}'" }, false);
            while (cursor.MoveNext()) { using var row = cursor.Current; row.Delete(); }
        });
    }

    private static Polygon ReadCoverage(FeatureClass fc, string globalIdField, string reference, CancellationToken cancellationToken,
        string? ownerPipelineId, out string? owner, out Exception? ownerError, bool includeOwner = true) {
        owner = null;
        ownerError = null;
        var id = ParseWorkspaceReference(reference);
        using var cursor = fc.Search(new QueryFilter { WhereClause = $"{globalIdField} = '{id.ToString("B").ToUpperInvariant()}' AND code = '{nameof(WorkspaceCoverage)}'" }, false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!cursor.MoveNext()) { throw new InvalidOperationException($"Workspace coverage '{reference}' is missing."); }
        using var feature = (Feature)cursor.Current;
        var polygon = feature.GetShape() as Polygon ?? throw new InvalidOperationException("Workspace coverage must be a polygon.");
        if (ownerPipelineId is not null) {
            try {
                if (cursor.MoveNext()) {
                    using var duplicate = cursor.Current;
                    throw new InvalidOperationException("Duplicate Workspace lock coverage.");
                }
                ValidateWorkspaceOwnerRow(feature, id, ownerPipelineId);
                if (includeOwner) { owner = GetStoredOwner(feature); }
            }
            catch (Exception exception) { ownerError = exception; }
        }
        return polygon;
    }

    private static Guid ParseWorkspaceReference(string reference) {
        var parts = reference.Split("::", StringSplitOptions.None);
        if (parts.Length != 2 || !string.Equals(parts[0], "surface", StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(parts[1], out var id)) {
            throw new InvalidOperationException("Invalid workspace coverage reference.");
        }
        return id;
    }
}
