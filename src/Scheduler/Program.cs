using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting.WindowsServices;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using ProductCatalogueAPI.Options;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution.Bathymetry;
using ProductCatalogue.Scheduler.Execution.ENC;
using ProductCatalogue.Scheduler.Execution.Publication;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogue.Scheduler.Execution;
using ProductCatalogue.Shared.Logging;

namespace ProductCatalogue.Scheduler;

internal static class Program
{
    /// <summary>Starts the independent console or Windows Service host.</summary>
    /// <param name="args">Host configuration overrides.</param>
    /// <returns>A task that completes when the host stops.</returns>
    public static async Task Main(string[] args) {
        // IIS and Windows Services may run without an interactive console.
        if (OperatingSystem.IsWindows() && Environment.UserInteractive) {
            try { Console.Title = "ProductCatalogue Scheduler"; }
            catch (IOException) { }
            catch (PlatformNotSupportedException) { }
        }
        // Resolve the actual hosting environment before creating the shared development sink.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        // Initialize the process-wide logger before registering or creating any ArcGIS services.
        var providers = new LoggerProviderCollection();
        var loggerConfiguration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console(outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
            .WriteTo.Providers(providers, restrictedToMinimumLevel: LogEventLevel.Warning);
        Log.Logger = DeveloperLog.Configure(loggerConfiguration, builder.Environment.IsDevelopment(), "Scheduler").CreateLogger();

        try {
            Log.Information("Scheduler Serilog logging initialized.");
            if (builder.Environment.IsDevelopment())
                Log.Information("Shared development log enabled. RollingPath: {RollingPath}.", DeveloperLog.GetPath());
            builder.Services.AddWindowsService(options => options.ServiceName = "ProductCatalogue Scheduler");
            builder.Logging.ClearProviders();
            // Retain Windows Service warning/error diagnostics without duplicating console output.
            if (WindowsServiceHelpers.IsWindowsService())
                builder.Logging.AddEventLog();
            // Both ILogger<T> and the static Serilog logger in Scheduler.Core must use the same sink.
            builder.Services.AddSerilog(Log.Logger, dispose: false, providers: providers);
            var settings = SchedulerSettings.Read(builder.Configuration, builder.Environment.IsDevelopment());
            builder.Services.AddSingleton(settings);
            // Let cooperative job cleanup and the bounded failure receipt finish during a normal service stop.
            builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(settings.StopGraceSeconds + settings.RequestTimeoutSeconds * 3 + 10));

            if (settings.HasCapabilities) {
                var baseAddress = settings.GetApiBaseUri();
                builder.Services.AddSingleton(_ => new ProductCatalogueClient(new HttpClient(CreateHandler()) {
                    BaseAddress = baseAddress,
                    Timeout = TimeSpan.FromSeconds(settings.RequestTimeoutSeconds)
                }, new HttpClient(CreateHandler()) {
                    BaseAddress = baseAddress,
                    Timeout = Timeout.InfiniteTimeSpan
                }));
                builder.Services.AddSingleton<ISchedulerStartup, SchedulerStartup>();
                builder.Services.AddHostedService<SchedulerWorker>();
            }

            if (settings.EncSourceEnabled) {
                builder.Services.AddSingleton<EncSourceReader>();
                if (settings.EncDetectionEnabled)
                    builder.Services.AddSingleton<DetectENCChangesJob>();
                if (settings.EncExecutionEnabled) {
                    builder.Services.AddSingleton<EncSnapshotBuilder>();
                    builder.Services.AddSingleton<ExportJob>();
                }
            }

            if (settings.EncSourceEnabled || settings.CataloguePublicationEnabled || settings.BathymetricDetectionEnabled)
                builder.Services.AddSingleton<IBathyDataManager, BathyDataManager>();

            if (settings.BathymetricDetectionEnabled) {
                builder.Services.AddSingleton<IBathymetricSurfaceChangeDetector, BathymetricSurfaceChangeDetector>();
                builder.Services.AddSingleton<DetectBathymetricSurfaceChangesJob>();
            }

            if (settings.PublicationEnabled || settings.CataloguePublicationEnabled) {
                builder.Services.AddOptions<SendToIcEncOptions>().Bind(builder.Configuration.GetSection(SendToIcEncOptions.SectionName))
                    .Validate(options => options.Mode != SendToIcEncMode.Simulation || builder.Environment.IsDevelopment(),
                        "Simulated publication is allowed only in Development.").ValidateOnStart();
            }
            if (settings.PublicationEnabled) {
                builder.Services.AddOptions<SendToIcEncOptions>(SendToIcEncOptions.BathymetricSectionName)
                    .Bind(builder.Configuration.GetSection(SendToIcEncOptions.BathymetricSectionName))
                    .Validate(options => options.Mode != SendToIcEncMode.Simulation || builder.Environment.IsDevelopment(),
                        "Simulated publication is allowed only in Development.").ValidateOnStart();
                builder.Services.AddSingleton<IcEncFtpsTransport>();
                builder.Services.AddSingleton<PublicationJob>();
            }

            if (settings.EncExecutionEnabled) {
                var configuration = builder.Configuration;
                builder.Services.AddSingleton(provider => new IsoIec8211ExportEngine(provider.GetRequiredService<ILogger<IsoIec8211ExportEngine>>(),
                    configuration["ArtifactsPath"] ?? throw new InvalidOperationException("ArtifactsPath is required for ENC execution."),
                    S100CompilerConfiguration.ResolveExecutablePath(configuration), ExportToolConfiguration.ResolveMapperExecutablePath(configuration),
                    ExportToolConfiguration.ResolveS57ExecutablePath(configuration)));
                builder.Services.AddSingleton<ISevenCsService, SevenCsService>();
                builder.Services.AddSingleton<IExportEngine>(provider => provider.GetRequiredService<IsoIec8211ExportEngine>());
                builder.Services.AddSingleton<ValidationJob>();
            }

            if (settings.CataloguePublicationEnabled)
                builder.Services.AddSingleton<ApplyAcceptedDatasetJob>();

            using var host = builder.Build();
            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ProductCatalogue.Scheduler");
            if (!settings.HasCapabilities)
                logger.LogInformation("Scheduler is configured without an execution capability.");
            await host.RunAsync();
        }
        catch (Exception exception) {
            // Startup failures can include configuration or native connection details in their messages.
            Log.Fatal("Scheduler terminated. FailureType: {FailureType}. StackTrace: {StackTrace}.", exception.GetType().Name, exception.StackTrace);
            throw;
        }
        finally {
            // The host does not own the static logger; flush it after hosted services have stopped.
            await Log.CloseAndFlushAsync();
        }
    }

    private static HttpClientHandler CreateHandler() => new() {
        UseDefaultCredentials = true,
        AllowAutoRedirect = false,
        UseCookies = false
    };
}
