namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Controls the API-owned recurrence and lease policy for the independent bathymetric detector.</summary>
public sealed class ScheduledJobOptions
{
    /// <summary>Configuration section owned by the ProductCatalogue API.</summary>
    public const string SectionName = "ScheduledJobs";

    /// <summary>Allows the API to create and lease bathymetric scan work when polled.</summary>
    public bool BathymetricDetectionEnabled { get; set; }

    /// <summary>Routes newly detected, verified ENC snapshots to the versioned SQL queue.</summary>
    public bool EncExecutionEnabled { get; set; }

    /// <summary>Moves mailbox retrieval and polling to the Scheduler host.</summary>
    public bool MailboxExecutionEnabled { get; set; }

    /// <summary>Moves periodic API workflow reconciliation dispatch to Scheduler.</summary>
    public bool MaintenanceExecutionEnabled { get; set; }

    /// <summary>Minimum time between materialized scan ticks.</summary>
    public int BathymetricIntervalSeconds { get; set; } = 60;

    /// <summary>Number of seconds a worker owns an execution unless it renews the lease.</summary>
    public int LeaseSeconds { get; set; } = 120;

    /// <summary>Maximum execution attempts before a scan is failed and left for the next tick.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Maximum number of seconds between recoverable attempts.</summary>
    public int RetryLimitSeconds { get; set; } = 120;
}
