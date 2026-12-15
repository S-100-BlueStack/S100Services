using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution;
using ProductCatalogue.Scheduler.Execution.Bathymetry;
using ProductCatalogue.Scheduler.Execution.ENC;
using ProductCatalogue.Scheduler.Execution.Publication;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogueAPI.Options;
using ArcGisHost = ArcGIS.Core.Hosting.Host;

namespace ProductCatalogue.Scheduler;

/// <summary>Provides the readiness barrier shared by every execution slot in a Scheduler process.</summary>
internal interface ISchedulerStartup
{
    /// <summary>Completes only after enabled capabilities have passed their local startup prerequisites.</summary>
    /// <param name="stoppingToken">Cancels startup when the host stops.</param>
    /// <returns>A task that faults if polling cannot safely begin.</returns>
    Task InitializeAsync(CancellationToken stoppingToken);
}

/// <summary>Checks local configuration and initializes enabled native services before the worker can acquire a lease.</summary>
/// <param name="services">Resolves the same singleton executors later used by polling slots.</param>
/// <param name="configuration">Effective configuration, including environment-specific overrides.</param>
/// <param name="settings">Enabled capabilities and native startup deadline.</param>
/// <param name="environment">Restricts simulated distributor transfer to Development.</param>
/// <param name="logger">Reports readiness without recording connection values or credentials.</param>
internal sealed class SchedulerStartup(IServiceProvider services, IConfiguration configuration, SchedulerSettings settings, IHostEnvironment environment, ILogger<SchedulerStartup> logger) : ISchedulerStartup
{
    /// <inheritdoc/>
    public async Task InitializeAsync(CancellationToken stoppingToken) {
        stoppingToken.ThrowIfCancellationRequested();
        logger.LogInformation("Checking Scheduler startup prerequisites. No jobs will be claimed until initialization completes.");

        // Validate both connection settings first: an absent writer path should be reported
        // before spending time initializing the source reader or any native component.
        if (settings.EncSourceEnabled)
            RequireConnection("Connections:S128Connection");
        var modes = new[] { configuration["SendToIcEnc:Mode"], configuration["BathymetricSurfaceDelivery:Mode"] };
        var simulationOnly = environment.IsDevelopment() &&
            modes.Any(mode => string.Equals(mode, "Simulation", StringComparison.OrdinalIgnoreCase)) &&
            modes.All(mode => string.IsNullOrWhiteSpace(mode) || string.Equals(mode, "Disabled", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "Simulation", StringComparison.OrdinalIgnoreCase));
        var initializeWriter = settings.CataloguePublicationEnabled &&
            (!simulationOnly || !string.IsNullOrWhiteSpace(configuration["Connections:S128PublicationConnection"]));
        if (initializeWriter)
            RequireConnection("Connections:S128PublicationConnection");

        if (settings.PublicationEnabled) {
            var profiles = services.GetRequiredService<IOptionsMonitor<SendToIcEncOptions>>();
            var publication = profiles.CurrentValue;
            var bathymetry = profiles.Get(SendToIcEncOptions.BathymetricSectionName);
            if (publication.Mode != SendToIcEncMode.Disabled || bathymetry.Mode == SendToIcEncMode.Disabled)
                ValidatePublicationConfiguration(publication, environment.IsDevelopment());
            if (bathymetry.Mode != SendToIcEncMode.Disabled) {
                PublicationJob.EnsureMode(bathymetry.Mode, bathymetry.Mode, environment.IsDevelopment());
                if (bathymetry.Mode == SendToIcEncMode.Live)
                    IcEncFtpsTransport.EnsureConfigured(bathymetry, bathymetric: true);
            }
            _ = services.GetRequiredService<PublicationJob>();
            logger.LogInformation("Distributor configuration checked. Mode: {Mode}.", publication.Mode);
        }
        if (settings.EncExecutionEnabled) {
            // Preserve the startup barrier and compiler configuration checks before any claim.
            var compiler = services.GetRequiredService<IsoIec8211ExportEngine>();
            _ = services.GetRequiredService<ValidationJob>();
            if (settings.EncSourceEnabled) {
                _ = services.GetRequiredService<ExportJob>();
                compiler.EnsureExportToolsAvailable();
            }
            RequireValidationCredentials();
            logger.LogInformation("ENC execution prerequisites checked.");
        }

        stoppingToken.ThrowIfCancellationRequested();
        if (!settings.EncSourceEnabled && !initializeWriter && !settings.BathymetricDetectionEnabled)
            return;

        using var startup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        startup.CancelAfter(TimeSpan.FromSeconds(settings.NativeStartupTimeoutSeconds));
        try {
            var manager = services.GetRequiredService<IBathyDataManager>();
            await RunNativeStepAsync("ArcGIS CoreHost", () => manager.RunOnStaAsync(() => ArcGisHost.Initialize(ArcGisHost.LicenseProductCode.ArcGISPro), startup.Token), startup.Token);
            if (settings.EncSourceEnabled) {
                var source = services.GetRequiredService<EncSourceReader>();
                if (settings.EncDetectionEnabled)
                    _ = services.GetRequiredService<DetectENCChangesJob>();
                await RunNativeStepAsync("ENC source reader", source.InitializeAsync, startup.Token);
            }
            if (initializeWriter) {
                var writer = services.GetRequiredService<CatalogueDatasetJob>();
                await RunNativeStepAsync("S-128 publication writer", writer.InitializeAsync, startup.Token);
            }
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested && startup.IsCancellationRequested) {
            throw new TimeoutException("Scheduler native initialization exceeded Scheduler:NativeStartupTimeoutSeconds; no jobs were claimed.");
        }
        stoppingToken.ThrowIfCancellationRequested();
    }

    /// <summary>Checks transport mode and its local prerequisites without attempting a provider connection.</summary>
    /// <param name="publication">The effective Scheduler publication settings.</param>
    /// <param name="development">Whether simulated transfer is permitted.</param>
    /// <exception cref="InvalidOperationException">The configured mode or live prerequisites are invalid.</exception>
    internal static void ValidatePublicationConfiguration(SendToIcEncOptions publication, bool development) {
        if (publication.Mode is not (SendToIcEncMode.Live or SendToIcEncMode.Simulation))
            throw new InvalidOperationException("Set SendToIcEnc:Mode to Live or Simulation when Scheduler:PublicationEnabled is true.");
        PublicationJob.EnsureMode(publication.Mode, publication.Mode, development);
        if (publication.Mode == SendToIcEncMode.Live)
            IcEncFtpsTransport.EnsureConfigured(publication);
    }

    /// <summary>Checks that an enabled native capability has an explicit local or UNC connection path.</summary>
    /// <param name="key">Configuration key whose value must never be logged.</param>
    private void RequireConnection(string key) {
        var path = configuration[key];
        if (string.IsNullOrWhiteSpace(path)) {
            logger.LogError("Scheduler connection configuration is missing or empty. ConfigurationKey: {ConfigurationKey}. No jobs were claimed.", key);
            throw new InvalidOperationException($"{key} is missing or empty. Configure it explicitly before enabling this Scheduler capability.");
        }
        if (!Path.IsPathFullyQualified(path)) {
            logger.LogError("Scheduler connection path is not fully qualified. ConfigurationKey: {ConfigurationKey}. No jobs were claimed.", key);
            throw new InvalidOperationException($"{key} must be a fully qualified geodatabase connection path.");
        }
        // Read and publication settings may deliberately name the same connection file.
        // Never infer write authorization from the presence of the reader setting.
        logger.LogInformation("Scheduler connection configuration present. ConfigurationKey: {ConfigurationKey}.", key);
    }

    /// <summary>Checks the presence of the credential inputs used by SevenCs without logging their contents or contacting the provider.</summary>
    private static void RequireValidationCredentials() {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("productcatalogue_7cs_credentials")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("productmanager_encryption_key")))
            throw new InvalidOperationException("Configure productcatalogue_7cs_credentials and productmanager_encryption_key before enabling ENC execution.");
    }

    /// <summary>Waits for a native startup step, preserving the existing bounded shutdown policy for uncancellable ArcGIS work.</summary>
    /// <param name="stage">Non-sensitive name of the component being initialized.</param>
    /// <param name="initialize">Starts the component on its existing ArcGIS execution lane.</param>
    /// <param name="token">Shared native startup and host shutdown deadline.</param>
    private async Task RunNativeStepAsync(string stage, Func<Task> initialize, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        logger.LogInformation("Initializing {Stage}.", stage);
        try {
            var execution = initialize();
            try {
                await execution.WaitAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {
                if (await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(settings.StopGraceSeconds))) != execution) {
                    logger.LogCritical("Scheduler startup stage did not stop within the configured grace period. Stage: {Stage}. No jobs were claimed; terminating the process.", stage);
                    Environment.Exit(1);
                }
                await execution;
                token.ThrowIfCancellationRequested();
            }
            token.ThrowIfCancellationRequested();
            logger.LogInformation("{Stage} initialized.", stage);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) {
            // Native exceptions can include connection details. Report the stage and type rather than the raw message.
            logger.LogError("Scheduler native startup failed. Stage: {Stage}. FailureType: {FailureType}. StackTrace: {StackTrace}.", stage, exception.GetType().Name, exception.StackTrace);
            throw new InvalidOperationException($"Scheduler initialization failed for {stage}. Check the corresponding ArcGIS configuration and access permissions; no jobs were claimed.");
        }
    }
}
