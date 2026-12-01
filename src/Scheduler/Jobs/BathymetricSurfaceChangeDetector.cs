using ProductCatalogue.Contracts;

namespace ProductCatalogue.Scheduler.Jobs;


/// <summary>Provides bathymetric source access and ProductCatalogue API access for a bounded scan.</summary>
/// <param name="dataManager">Read-only access to S128 Surfaces, constraints and deconflicted surveys.</param>
/// <param name="bathymetricSurfaceClient">Client for export reservations and completions.</param>
internal sealed class BathymetricSurfaceChangeDetector(IBathyDataManager dataManager, BathymetricSurfaceClient bathymetricSurfaceClient) : IBathymetricSurfaceChangeDetector
{
    private readonly IBathyDataManager _dataManager = dataManager;
    private readonly BathymetricSurfaceClient _bathymetricSurfaceClient = bathymetricSurfaceClient;


    /// <inheritdoc/>
    /// <exception cref="NotImplementedException">The detector has no scan implementation.</exception>
    public async Task DetectAsync(DateTime? lastSuccessfulRunUtc, DateTime scanThroughUtc, CancellationToken cancellationToken) {

        // Get AOI
        var aois = await _dataManager.ReadBathymetricAoisAsync(cancellationToken);


        // Get FeatureServices as Geodatabase 
        await _dataManager.RunOnStaAsync(() => {
            using var constraintsGDB = _dataManager.OpenFeatureService(BathymetricSource.Constraints);
            using var deconflictedGDB = _dataManager.OpenFeatureService(BathymetricSource.DeconflictedSurveys);

            // Open feature classes and read rows here.
        }, cancellationToken);

        var exportId = Guid.NewGuid();
        string[] datasetNames = [];


        // Post results
        var request = new BathymetricChangeReport(exportId, datasetNames);
        var res = await _bathymetricSurfaceClient.ReserveAsync(request, cancellationToken);


        cancellationToken.ThrowIfCancellationRequested();
        throw new NotImplementedException("Bathymetric change detection is not implemented.");
    }
}
