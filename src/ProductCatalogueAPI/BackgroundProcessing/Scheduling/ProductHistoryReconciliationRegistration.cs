using Hangfire;
using ProductCatalogueAPI.Jobs;

namespace ProductCatalogueAPI.BackgroundProcessing.Scheduling;

/// <summary>The existing Worker owns registration and execution; the API never starts a maintenance server.</summary>
public sealed class ProductHistoryReconciliationRegistration(IRecurringJobManager jobs, IConfiguration configuration) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) {
        if (configuration.GetValue<bool>("ScheduledJobs:MaintenanceExecutionEnabled")) {
            jobs.RemoveIfExists("product-history-reconciliation");
            return Task.CompletedTask;
        }
        // The existing single Worker consumes the default queue. A separate maintenance
        // queue would have no consumer and an extra server would change process isolation.
        jobs.AddOrUpdate<ProductHistoryReconciliationJob>(
            "product-history-reconciliation", "default",
            job => job.RunAsync(CancellationToken.None),
            "*/15 * * * *",
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
