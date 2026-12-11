using ArcGIS.Core.Geometry;
using ProductCatalogue.Scheduler.Execution.Bathymetry;

namespace TestProductCatalogueAPI.Integration.ArcGis;

/// <summary>Exercises the Scheduler's historical comparison with in-memory ArcGIS polygons.</summary>
[Trait("Category", "ArcGis")]
public sealed class BathymetricFootprintTests
{
    /// <summary>A depth change remains visible even when the deconflicted survey footprint is identical.</summary>
    [Fact]
    public async Task ChangedConstraintDepthIsNotHiddenByUnchangedSurvey() {
        ArcGIS.Core.Hosting.Host.Initialize();
        var after = new DateTime(2026, 12, 1, 13, 0, 0, DateTimeKind.Utc);
        var before = after.AddHours(-1);
        var changed = Square(1);
        var unchanged = Square(5);
        var data = new HistoricalInputs(before, after, changed, unchanged);
        var detector = new BathymetricSurfaceChangeDetector(data);

        Assert.Equal("BATHY_CHANGED", Assert.Single(await detector.DetectAsync(before, after, CancellationToken.None)));
    }

    /// <summary>Creates a unit square in the same spatial reference as the catalogue AOIs.</summary>
    /// <param name="x">Western edge in degrees.</param>
    /// <returns>A polygon suitable for comparing historical footprints.</returns>
    private static Polygon Square(double x) =>
        PolygonBuilderEx.CreatePolygon(EnvelopeBuilderEx.CreateEnvelope(x, 55, x + 1, 56, SpatialReferences.WGS84));

    /// <summary>Returns historical survey and constraint observations for the two exact scan boundaries.</summary>
    /// <param name="before">Historical checkpoint in UTC.</param>
    /// <param name="after">Upper bound in UTC.</param>
    /// <param name="changed">Constraint whose depth changes between snapshots.</param>
    /// <param name="unchanged">Survey footprint and catalogue AOI outside the changed area.</param>
    private sealed class HistoricalInputs(DateTime before, DateTime after, Polygon changed, Polygon unchanged) : IBathyDataManager
    {
        /// <inheritdoc/>
        public Task RunOnStaAsync(Action work, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            work();
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<BathymetricAoi>> ReadBathymetricAoisAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<BathymetricAoi>>([new(changed, "BATHY_CHANGED"), new(unchanged, "BATHY_UNCHANGED")]);

        /// <inheritdoc/>
        public Task<IReadOnlyList<BathymetricFootprint>> ReadFootprintsAsync(BathymetricSource source, DateTime atUtc, CancellationToken token) {
            Assert.Equal(DateTimeKind.Utc, atUtc.Kind);
            Assert.Contains(atUtc, new[] { before, after });
            IReadOnlyList<BathymetricFootprint> footprints = source == BathymetricSource.Constraints
                ? [new(changed, atUtc == before ? "10" : "15")]
                : [new(changed, "survey-a"), new(unchanged, "survey-b")];
            return Task.FromResult(footprints);
        }
    }
}
