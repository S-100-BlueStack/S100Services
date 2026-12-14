namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Controls queue admission for API-owned work, lease duration and attempt budgets.</summary>
public sealed class ScheduledJobOptions
{
    /// <summary>Configuration section owned by the ProductCatalogue API.</summary>
    public const string SectionName = "ScheduledJobs";

    /// <summary>Number of seconds a worker owns an execution unless it renews the lease.</summary>
    public int LeaseSeconds { get; set; } = 120;

    /// <summary>Attempt budget for safe work including snapshot, compilation, validation and registration. Publication always has one attempt.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Maximum number of seconds between recoverable attempts.</summary>
    public int RetryLimitSeconds { get; set; } = 120;
}
