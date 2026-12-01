using Hangfire;
using ProductCatalogueAPI.Services.Distribution;

namespace ProductCatalogueAPI.Jobs;

/// <summary>Worker-only Hangfire entry point for the acceptance-triggered finalization.</summary>
public sealed class FinalizeEncPackageJob(IEncPackageFinalizationService service, IConfiguration? configuration = null)
{
    [AutomaticRetry(Attempts = 0)]
    public Task RunAsync(Guid packageId, CancellationToken cancellationToken) =>
        configuration?.GetValue<bool>("ScheduledJobs:MaintenanceExecutionEnabled") == true ? Task.CompletedTask : service.FinalizeAsync(packageId, cancellationToken);
}
