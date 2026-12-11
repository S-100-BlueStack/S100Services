using ArcGIS.Core.Geometry;

namespace ProductCatalogue.Scheduler.Execution.Bathymetry;

/// <summary>Compares historical footprints and intersects their differences with the bathymetric catalogue.</summary>
/// <param name="dataManager">Read-only access to the three ArcGIS services.</param>
internal sealed class BathymetricSurfaceChangeDetector(IBathyDataManager dataManager) : IBathymetricSurfaceChangeDetector
{
    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> DetectAsync(DateTime? lastSuccessfulRunUtc, DateTime scanThroughUtc, CancellationToken cancellationToken) {
        var aois = await dataManager.ReadBathymetricAoisAsync(cancellationToken);
        var datasets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in Enum.GetValues<BathymetricSource>()) {
            var before = lastSuccessfulRunUtc is DateTime previous
                ? await dataManager.ReadFootprintsAsync(source, previous, cancellationToken) : null;
            var after = await dataManager.ReadFootprintsAsync(source, scanThroughUtc, cancellationToken);
            // The first complete observation establishes a baseline for existing footprints.
            if (before is not null)
                await dataManager.RunOnStaAsync(() => MatchChanges(before, after, aois, datasets, cancellationToken), cancellationToken);
        }
        return datasets.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Diffs each survey or constraint depth independently so overlap cannot hide a change.</summary>
    private static void MatchChanges(IReadOnlyList<BathymetricFootprint> before, IReadOnlyList<BathymetricFootprint> after,
        IReadOnlyList<BathymetricAoi> aois, HashSet<string> datasets, CancellationToken token) {
        var engine = GeometryEngine.Instance;
        var spatialReference = SpatialReferenceBuilder.CreateSpatialReference(4326);
        var oldGroups = before.ToLookup(item => item.Value, StringComparer.Ordinal);
        var newGroups = after.ToLookup(item => item.Value, StringComparer.Ordinal);
        Geometry? Union(IEnumerable<BathymetricFootprint> group) {
            var projected = group.Select(item => engine.Project(item.Geometry, spatialReference)).ToArray();
            return projected.Length == 0 ? null : engine.Union(projected);
        }

        foreach (var key in oldGroups.Select(group => group.Key).Union(newGroups.Select(group => group.Key), StringComparer.Ordinal)) {
            token.ThrowIfCancellationRequested();
            var oldShape = Union(oldGroups[key]);
            var newShape = Union(newGroups[key]);
            var change = oldShape is null ? newShape : newShape is null ? oldShape : engine.SymmetricDifference(oldShape, newShape);
            if (change is null || change.IsEmpty)
                continue;
            foreach (var aoi in aois) {
                token.ThrowIfCancellationRequested();
                if (engine.Intersects(engine.Project(aoi.Geometry, spatialReference), change))
                    datasets.Add(aoi.DatasetName);
            }
        }
    }
}
