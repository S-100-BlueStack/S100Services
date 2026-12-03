using Serilog;

namespace ProductCatalogue.Shared.Logging;

/// <summary>Configures one per-user development log shared by the independent API and Scheduler processes.</summary>
internal static class DeveloperLog
{
    /// <summary>Returns the rolling file path independently of the host's content root or working directory.</summary>
    /// <param name="localApplicationData">Optional isolated local-app-data directory for tests.</param>
    /// <returns>Absolute path template; Serilog appends the date and any size-roll sequence.</returns>
    internal static string GetPath(string? localApplicationData = null) => Path.Combine(localApplicationData ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProductCatalogue", "Logs", "Developer-.log");

    /// <summary>Adds development-only, multi-process file logging while preserving the host's existing sinks and levels.</summary>
    /// <param name="configuration">Existing Serilog configuration.</param>
    /// <param name="isDevelopment">The host's resolved environment, including command-line overrides.</param>
    /// <param name="application">Identifies the producing process in the combined log.</param>
    /// <param name="localApplicationData">Optional isolated local-app-data directory for tests.</param>
    /// <returns>The same logger configuration, ready for logger creation.</returns>
    internal static LoggerConfiguration Configure(LoggerConfiguration configuration, bool isDevelopment, string application, string? localApplicationData = null) {
        if (!isDevelopment)
            return configuration;

        // Both applications must use identical path and rolling policies so concurrent writes share the same files.
        return configuration.Enrich.WithProperty("Application", application).WriteTo.File(GetPath(localApplicationData),
            rollingInterval: RollingInterval.Day, shared: true, buffered: false, fileSizeLimitBytes: 50L * 1024 * 1024,
            rollOnFileSizeLimit: true, retainedFileCountLimit: 14,
            outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3}] [{Application}] {SourceContext} {Message:lj}{NewLine}{Exception}");
    }
}
