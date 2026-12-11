using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution.Bathymetry;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Executes the bathymetric detector for the API-issued UTC window.</summary>
public sealed class DetectBathymetricSurfaceChangesJob(IBathymetricSurfaceChangeDetector detector)
{
    /// <summary>Runs the detector; a failed or incomplete scan cannot submit a checkpoint.</summary>
    public async Task<string[]> RunAsync(BathymetricScanPlan plan, CancellationToken token) {
        if (plan.AfterUtc >= plan.ThroughUtc || plan.ThroughUtc.Offset != TimeSpan.Zero ||
            plan.AfterUtc is { Offset: var offset } && offset != TimeSpan.Zero)
            throw new InvalidDataException("The scheduler needs a strictly increasing UTC source window.");

        var datasets = await detector.DetectAsync(plan.AfterUtc?.UtcDateTime, plan.ThroughUtc.UtcDateTime, token);
        token.ThrowIfCancellationRequested();
        return datasets.ToArray();
    }
}
