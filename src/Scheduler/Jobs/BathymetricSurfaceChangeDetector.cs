namespace ProductCatalogue.Scheduler.Jobs;


/// <summary>Provides bathymetric read-only source access for a bounded scan.</summary>
/// <param name="dataManager">Read-only access to S128 Surfaces, constraints and deconflicted surveys.</param>
internal sealed class BathymetricSurfaceChangeDetector(IBathyDataManager dataManager) : IBathymetricSurfaceChangeDetector
{
    /// <inheritdoc/>
    /// <exception cref="NotImplementedException">The detector has no scan implementation.</exception>
    public async Task<IReadOnlyList<string>> DetectAsync(DateTime? lastSuccessfulRunUtc, DateTime scanThroughUtc, CancellationToken cancellationToken) {

        // Get AOI
        await dataManager.ReadBathymetricAoisAsync(cancellationToken);


        // Get FeatureServices as Geodatabase 
        await dataManager.RunOnStaAsync(() => {
            using var constraintsGDB = dataManager.OpenFeatureService(BathymetricSource.Constraints);
            using var deconflictedGDB = dataManager.OpenFeatureService(BathymetricSource.DeconflictedSurveys);

            // Open feature classes and read rows here.
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        throw new NotImplementedException("Bathymetric change detection is not implemented.");
    }
}
