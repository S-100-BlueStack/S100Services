namespace ProductCatalogue.Scheduler;

/// <summary>Defines the execution capabilities and HTTP timing policy of an individual Scheduler process.</summary>
internal sealed class SchedulerSettings
{
    internal const string Section = "Scheduler";

    /// <summary>API root including any IIS application path.</summary>
    public string? ApiBaseUrl { get; set; }
    /// <summary>Allows HTTP exclusively for local development on a loopback address.</summary>
    public bool AllowInsecureLoopback { get; set; }
    /// <summary>Whether this process can execute the bathymetric detector.</summary>
    public bool BathymetricDetectionEnabled { get; set; }
    /// <summary>Enables native archive reads and source snapshot construction.</summary>
    public bool EncSourceEnabled { get; set; }
    /// <summary>Enables automatic ENC detection when native ENC source access is enabled.</summary>
    public bool EncDetectionEnabled { get; set; } = true;
    /// <summary>Seconds between external ENC detection ticks.</summary>
    public int EncDetectionIntervalSeconds { get; set; } = 60;
    /// <summary>Seconds between external bathymetric detection ticks.</summary>
    public int BathymetricDetectionIntervalSeconds { get; set; } = 60;
    /// <summary>Enables publication dispatch and provider transfer.</summary>
    public bool PublicationEnabled { get; set; }
    /// <summary>Enables separate bounded ENC compiler and validator execution slots.</summary>
    public bool EncExecutionEnabled { get; set; }
    /// <summary>Enables the dedicated external validation mailbox slot.</summary>
    public bool MailboxExecutionEnabled { get; set; }
    /// <summary>Enables separate Scheduler slots for API-owned reconciliation.</summary>
    public bool MaintenanceExecutionEnabled { get; set; }
    /// <summary>Enables the dedicated external S-128 writer for accepted pairs.</summary>
    public bool CataloguePublicationEnabled { get; set; }
    /// <summary>Maximum runtime including artifact transfer. Providers receive cooperative cancellation.</summary>
    public int ExecutionTimeoutSeconds { get; set; } = 3600;
    /// <summary>Time for an execution to stop after cancellation before the process is restarted.</summary>
    public int StopGraceSeconds { get; set; } = 10;
    /// <summary>Time limit for enabled bathymetric CoreHost initialization.</summary>
    public int NativeStartupTimeoutSeconds { get; set; } = 60;
    /// <summary>Delay between polls that return no work.</summary>
    public int PollSeconds { get; set; } = 5;
    /// <summary>Preferred renewal delay. Short leases can trigger an earlier heartbeat.</summary>
    public int HeartbeatSeconds { get; set; } = 30;
    /// <summary>Timeout per job-protocol HTTP request.</summary>
    public int RequestTimeoutSeconds { get; set; } = 10;
    /// <summary>Maximum connection failure backoff between claim cycles.</summary>
    public int ConnectionBackoffSeconds { get; set; } = 60;

    internal bool HasCapabilities => BathymetricDetectionEnabled || EncSourceEnabled || PublicationEnabled || EncExecutionEnabled || MailboxExecutionEnabled || MaintenanceExecutionEnabled || CataloguePublicationEnabled;

    internal static SchedulerSettings Read(IConfiguration configuration, bool isDevelopment) {
        var settings = configuration.GetSection(Section).Get<SchedulerSettings>() ?? new();
        if (settings.PollSeconds is < 1 or > 300 || settings.HeartbeatSeconds is < 1 or > 1800 ||
            settings.RequestTimeoutSeconds is < 1 or > 30 || settings.ConnectionBackoffSeconds is < 1 or > 3600 ||
            settings.ExecutionTimeoutSeconds is < 30 or > 21600 || settings.StopGraceSeconds is < 1 or > 25 ||
            settings.NativeStartupTimeoutSeconds is < 5 or > 300 ||
            settings.EncDetectionIntervalSeconds is < 30 or > 86400 || settings.BathymetricDetectionIntervalSeconds is < 30 or > 86400)
            throw new InvalidOperationException("Scheduler timing settings are outside the supported ranges.");
        if (settings.AllowInsecureLoopback && !isDevelopment)
            throw new InvalidOperationException("Insecure loopback is only available in the Development environment.");
        if (settings.HasCapabilities)
            _ = settings.GetApiBaseUri();
        return settings;
    }

    internal Uri GetApiBaseUri() {
        if (!Uri.TryCreate(ApiBaseUrl, UriKind.Absolute, out var uri)
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || (uri.Scheme != Uri.UriSchemeHttps && !(AllowInsecureLoopback && uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp)))
            throw new InvalidOperationException("Configure Scheduler:ApiBaseUrl as an HTTPS API root without credentials, query or fragment.");

        return new Uri(uri.AbsoluteUri.TrimEnd('/') + '/');
    }
}
