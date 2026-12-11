namespace ProductCatalogue.Scheduler.Execution.Bathymetry;

/// <summary>Processes bathymetric source changes through a fixed UTC cutoff.</summary>
public interface IBathymetricSurfaceChangeDetector
{
    /// <summary>Processes source changes in the supplied UTC scan window.</summary>
    /// <param name="lastSuccessfulRunUtc">Cutoff saved by the previous successful scan. Use it as the exclusive lower bound for change timestamps. When null, there is no saved checkpoint and the source's initial baseline applies.</param>
    /// <param name="scanThroughUtc">UTC cutoff captured before this scan starts. Include changes at this timestamp and leave newer changes for the next scan.</param>
    /// <param name="cancellationToken">Cancels work for this scan.</param>
    /// <returns>Canonical dataset names affected in the completed window. An empty list means no changes.</returns>
    Task<IReadOnlyList<string>> DetectAsync(DateTime? lastSuccessfulRunUtc, DateTime scanThroughUtc, CancellationToken cancellationToken);
}
