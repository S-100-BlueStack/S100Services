using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using System.Diagnostics;

namespace DataCatalague.Api.Repositories;

public partial class PackageRepository
{
    /// <summary>Reads one Workspace using the same semantics as a multi-Workspace batch.</summary>
    internal (IReadOnlyList<(string PackageId, string? ShortId, string AoiJson)> Items, int TotalCount) ReadWorkspacePackagePage(
        string pipelineId, Polygon workspace, int page, int pageSize, CancellationToken cancellationToken,
        out double spatialQueryMs, out double packageHydrationMs) {
        var result = this.ReadWorkspacePackagePages([new(pipelineId, workspace, page, pageSize, cancellationToken)], out _)[0];
        spatialQueryMs = result.SpatialQueryMs;
        packageHydrationMs = result.PackageHydrationMs;
        if (result.Error is { } exception) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw(); }
        return (result.Items.Select(item => (item.PackageId, item.ShortId, item.AoiJson ?? throw new InvalidOperationException("Missing requested Package AOI."))).ToArray(), result.TotalCount);
    }

    /// <summary>Reads independent Workspace package pages with one connection and spatial feature class.</summary>
    internal IReadOnlyList<WorkspacePackagePageReadResult> ReadWorkspacePackagePages(
        IReadOnlyList<WorkspacePackagePageQuery> reads, out double scopeOpenMs) {
        ArgumentNullException.ThrowIfNull(reads);
        scopeOpenMs = 0;
        if (reads.Count == 0) { return []; }
        var setup = Stopwatch.StartNew();
        using var connector = this.createGeodatabase();
        using var fc = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = fc.GetDefinition();
        scopeOpenMs = setup.Elapsed.TotalMilliseconds;
        var results = new WorkspacePackagePageReadResult[reads.Count];

        for (var index = 0; index < reads.Count; index++) {
            var read = reads[index];
            var spatialQueryCount = 0;
            var aoiHydrationAttempts = 0;
            var spatialQueryMs = 0.0;
            var packageHydrationMs = 0.0;
            try {
                read.CancellationToken.ThrowIfCancellationRequested();
                var queryTimer = Stopwatch.StartNew();
                IReadOnlyList<(PackageState Package, ulong BindingPosition)> matches;
                try {
                    spatialQueryCount++;
                    matches = this.FindWorkspacePackages(read.PipelineId, read.Geometry, fc, definition, read.CancellationToken);
                }
                finally { spatialQueryMs = queryTimer.Elapsed.TotalMilliseconds; }

                var hydrationTimer = Stopwatch.StartNew();
                IReadOnlyList<WorkspacePackageRow> items;
                try {
                    var offset = ((long)read.Page - 1) * read.PageSize;
                    if (offset >= matches.Count) { items = []; }
                    else {
                        var pageItems = new List<WorkspacePackageRow>(Math.Min(read.PageSize, matches.Count));
                        foreach (var (package, bindingPosition) in matches.Skip((int)offset).Take(read.PageSize)) {
                            read.CancellationToken.ThrowIfCancellationRequested();
                            // Membership is already proven. Count attempts even when ReadAoi throws.
                            string? aoiJson = null;
                            if (read.IncludeAoi) {
                                aoiHydrationAttempts++;
                                aoiJson = this.ReadAoi(connector, package, read.CancellationToken);
                                if (string.IsNullOrWhiteSpace(aoiJson)) { throw new InvalidOperationException("Missing requested Package AOI."); }
                            }
                            pageItems.Add(new(package.Id!.Value, package.MetaData?.ShortId, aoiJson, bindingPosition));
                        }
                        items = pageItems;
                    }
                    read.CancellationToken.ThrowIfCancellationRequested();
                }
                finally { packageHydrationMs = hydrationTimer.Elapsed.TotalMilliseconds; }
                results[index] = new(items, matches.Count, spatialQueryMs, packageHydrationMs, spatialQueryCount, aoiHydrationAttempts, null);
            }
            catch (Exception exception) {
                // A missing AOI or a canceled caller must not invalidate another page in the batch.
                results[index] = new([], 0, spatialQueryMs, packageHydrationMs, spatialQueryCount, aoiHydrationAttempts, exception);
            }
        }
        return results;
    }

    private IReadOnlyList<(PackageState Package, ulong BindingPosition)> FindWorkspacePackages(
        string pipelineId, Polygon workspace, FeatureClass featureClass, FeatureClassDefinition definition, CancellationToken cancellationToken) {
        // Filter the indexed AOI rows using the requested Workspace polygon, then retain
        // active Pipeline bindings and current AOI references exactly as in the single read.
        var matches = this.FindIntersectingAois(workspace, featureClass, definition, cancellationToken);
        var candidates = new List<(PackageState Package, ulong BindingPosition)>();
        foreach (var match in matches) {
            cancellationToken.ThrowIfCancellationRequested();
            if (this._assignments.GetActiveBindingPosition(match.Key, pipelineId) is { } bindingPosition
                && this._packages.TryGetValue(match.Key, out var package) && package.GeometryRef is { } reference && match.Value.Contains(reference)) {
                candidates.Add((package, bindingPosition));
            }
        }
        return candidates.OrderBy(candidate => candidate.Package.Id!.Value, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Tests only the package's current AOI reference; no detail geometry is loaded.</summary>
    internal bool AoiIntersectsWorkspace(string aoiReference, Polygon workspace, CancellationToken cancellationToken) =>
        this.AoiIntersectsWorkspaces(aoiReference, [workspace], cancellationToken)[0];

    /// <summary>Tests multiple workspaces with one geodatabase and feature class read scope.</summary>
    internal IReadOnlyList<bool> AoiIntersectsWorkspaces(string aoiReference, IReadOnlyList<Polygon> workspaces, CancellationToken cancellationToken) =>
        this.AoiIntersectsWorkspacesCore(aoiReference, workspaces, false, cancellationToken, out _);

    /// <summary>Evaluates the captured AOI and the same intersection predicate, including an empty Pipeline.</summary>
    internal (Polygon Aoi, IReadOnlyList<bool> Intersections) EvaluatePreviewIntersections(
        string? aoiReference, IReadOnlyList<Polygon> workspaces, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(aoiReference)) { throw new InvalidOperationException("Package AOI reference is missing."); }
        var intersections = this.AoiIntersectsWorkspacesCore(aoiReference, workspaces, true, cancellationToken, out var aoi);
        return (aoi!, intersections);
    }

    internal static Polygon RequireUsablePreviewPolygon(Geometry? shape) {
        if (shape is not Polygon polygon || polygon.IsEmpty || polygon.SpatialReference is null || polygon.SpatialReference.IsUnknown
            || !double.IsFinite(polygon.Area) || polygon.Area <= 0
            || polygon.Points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y))
            || !GeometryEngine.Instance.IsSimpleAsFeature(polygon)) {
            throw new InvalidOperationException("Assignment preview requires usable coverage polygons.");
        }
        return polygon;
    }

    private IReadOnlyList<bool> AoiIntersectsWorkspacesCore(string aoiReference, IReadOnlyList<Polygon> workspaces,
        bool verifyAoi, CancellationToken cancellationToken, out Polygon? evaluatedAoi) {
        ArgumentNullException.ThrowIfNull(workspaces);
        cancellationToken.ThrowIfCancellationRequested();
        evaluatedAoi = null;
        // Retain the legacy shortcut for saved bindings. Preview must prove that
        // the referenced AOI exists even when there are no Workspace candidates.
        if (!verifyAoi && workspaces.Count == 0) { return []; }

        var parts = aoiReference.Split("::", StringSplitOptions.None);
        if (parts.Length != 2 || !string.Equals(parts[0], "surface", StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(parts[1], out var id)) {
            throw new InvalidOperationException("Invalid package AOI reference.");
        }
        using var connector = this.createGeodatabase();
        using var fc = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = fc.GetDefinition();
        var spatialReference = definition.GetSpatialReference();
        if (spatialReference is null || spatialReference.IsUnknown) { throw new InvalidOperationException("Package AOI coverage requires a known spatial reference."); }
        if (verifyAoi) {
            // Resolve the exact reference and PackageCoverage code using the existing
            // authoritative read, in the same native calculation as the spatial queries.
            evaluatedAoi = RequireUsablePreviewPolygon(this.ReadStoredShape(connector, aoiReference,
                nameof(S100FC.S840.FeatureTypes.PackageCoverage), cancellationToken, "surface"));
            if (!evaluatedAoi.SpatialReference.IsEqual(spatialReference)) {
                throw new InvalidOperationException("Package AOI spatial reference does not match coverage.");
            }
        }
        var globalIdField = definition.GetGlobalIDField();
        var whereClause = $"{globalIdField} = '{id.ToString("B").ToUpperInvariant()}' AND code = '{nameof(S100FC.S840.FeatureTypes.PackageCoverage)}'";
        var intersections = new bool[workspaces.Count];
        for (var index = 0; index < workspaces.Count; index++) {
            cancellationToken.ThrowIfCancellationRequested();
            var workspace = workspaces[index];
            var sameSpatialReference = workspace.SpatialReference.IsEqual(spatialReference);
            var geometry = sameSpatialReference ? workspace : GeometryEngine.Instance.Project(workspace, spatialReference);
            if (verifyAoi && !sameSpatialReference) { RequireUsablePreviewPolygon(geometry); }
            var filter = new SpatialQueryFilter {
                FilterGeometry = geometry,
                SpatialRelationship = SpatialRelationship.Intersects,
                // Retain the current AOI reference check so replaced historical rows cannot match.
                WhereClause = whereClause,
                SubFields = globalIdField,
            };
            using var cursor = fc.Search(filter, false);
            intersections[index] = cursor.MoveNext();
            if (intersections[index]) { using var row = cursor.Current; }
            cancellationToken.ThrowIfCancellationRequested();
        }
        return intersections;
    }
}
