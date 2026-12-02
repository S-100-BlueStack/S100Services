using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Options;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogue.Scheduler.Execution;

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
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Services.AddWindowsService(options => options.ServiceName = "ProductCatalogue Scheduler");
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
            builder.Services.AddHostedService<SchedulerWorker>();
        }

        if (settings.EncSourceEnabled)
            builder.Services.AddSingleton<EncSourceExecutor>();

        if (settings.EncSourceEnabled || settings.CataloguePublicationEnabled)
            builder.Services.AddSingleton<IBathyDataManager, BathyDataManager>();

        if (settings.PublicationEnabled) {
            builder.Services.AddOptions<SendToIcEncOptions>().Bind(builder.Configuration.GetSection(SendToIcEncOptions.SectionName));
            builder.Services.AddSingleton<IcEncFtpsTransport>();
            builder.Services.AddSingleton<PublicationExecutor>();
        }

        if (settings.EncExecutionEnabled) {
            var configuration = builder.Configuration;
            builder.Services.AddSingleton(provider => new IsoIec8211ExportEngine(provider.GetRequiredService<ILogger<IsoIec8211ExportEngine>>(),
                configuration["ArtifactsPath"] ?? throw new InvalidOperationException("ArtifactsPath is required for ENC execution."),
                S100CompilerConfiguration.ResolveExecutablePath(configuration), ExportToolConfiguration.ResolveMapperExecutablePath(configuration),
                ExportToolConfiguration.ResolveS57ExecutablePath(configuration)));
            builder.Services.AddSingleton<ISevenCsService, SevenCsService>();
            builder.Services.AddSingleton<EncMemberExecutor>();
        }

        if (settings.CataloguePublicationEnabled)
            builder.Services.AddSingleton<EncPublicationWriter>();

        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ProductCatalogue.Scheduler");
        if (!settings.HasCapabilities)
            logger.LogInformation("Scheduler is configured without an execution capability.");
        await host.RunAsync();
    }

    private static HttpClientHandler CreateHandler() => new() {
        UseDefaultCredentials = true,
        AllowAutoRedirect = false,
        UseCookies = false
    };
}
