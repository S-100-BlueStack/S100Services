namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Controls API-owned recurrence admission, lease duration and attempt budgets.</summary>
public sealed class ScheduledJobOptions
{
    /// <summary>Configuration section owned by the ProductCatalogue API.</summary>
    public const string SectionName = "ScheduledJobs";

    /// <summary>Allows the API to create and lease bathymetric scan work when polled.</summary>
    public bool BathymetricDetectionEnabled { get; set; }

    /// <summary>Allows the API to issue recurring ENC source scans. Manual snapshot requests remain available.</summary>
    public bool EncDetectionEnabled { get; set; } = true;

    /// <summary>Allows due mailbox retrieval work to be claimed in Live or Simulation mode.</summary>
    public bool MailboxExecutionEnabled { get; set; } = true;

    /// <summary>Allows the Scheduler to dispatch recurring accepted-package reconciliation.</summary>
    public bool MaintenanceExecutionEnabled { get; set; } = true;

    /// <summary>Enables automatic publication admission only in the configured paired simulation workflow.</summary>
    public bool AutomaticSimulationPublicationEnabled { get; set; }

    /// <summary>Minimum time between materialized scan ticks.</summary>
    public int BathymetricIntervalSeconds { get; set; } = 60;

    /// <summary>Number of seconds a worker owns an execution unless it renews the lease.</summary>
    public int LeaseSeconds { get; set; } = 120;

    /// <summary>Maximum execution attempts before a scan is failed and left for the next tick.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Maximum number of seconds between recoverable attempts.</summary>
    public int RetryLimitSeconds { get; set; } = 120;
}
