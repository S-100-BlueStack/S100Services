using Microsoft.Extensions.Options;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogueAPI.Services.ValidationEmail;
using ProductCatalogueAPI.Services.ValidationEmail.Providers.IcEnc;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.SevenCs;

namespace ProductCatalogue.Scheduler;

internal static class Program
{
    /// <summary>Starts the independent console or Windows Service host.</summary>
    /// <param name="args">Host configuration overrides.</param>
    /// <returns>A task that completes when the host stops.</returns>
    public static async Task Main(string[] args) {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Services.AddWindowsService(options => options.ServiceName = "ProductCatalogue Scheduler");
        var settings = SchedulerSettings.Read(builder.Configuration, builder.Environment.IsDevelopment());
        builder.Services.AddSingleton(settings);

        if (settings.BathymetricDetectionEnabled || settings.EncExecutionEnabled || settings.MailboxExecutionEnabled || settings.MaintenanceExecutionEnabled) {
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

        if (settings.EncExecutionEnabled) {
            var configuration = builder.Configuration;
            builder.Services.AddSingleton(provider => new IsoIec8211ExportEngine(provider.GetRequiredService<ILogger<IsoIec8211ExportEngine>>(),
                configuration["ArtifactsPath"] ?? throw new InvalidOperationException("ArtifactsPath is required for ENC execution."),
                S100CompilerConfiguration.ResolveExecutablePath(configuration), ExportToolConfiguration.ResolveMapperExecutablePath(configuration),
                ExportToolConfiguration.ResolveS57ExecutablePath(configuration)));
            builder.Services.AddSingleton<ISevenCsService, SevenCsService>();
            builder.Services.AddSingleton<EncMemberExecutor>();
        }

        if (settings.MailboxExecutionEnabled) {
            var email = new ValidationEmailOptions();
            ValidationEmailOptions.BindSettings(builder.Configuration, email);
            if (email.Mode == ValidationEmailMode.Disabled || !email.IsValid())
                throw new InvalidOperationException("Configure the Scheduler's validation mailbox and its live provider credentials.");
            builder.Services.AddSingleton(email);
            builder.Services.AddSingleton(Options.Create(email));
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<IValidationEmailParser, IcEncReportParser>();
            builder.Services.AddHttpClient("ValidationGraph", client => client.Timeout = TimeSpan.FromSeconds(60))
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
            builder.Services.AddSingleton<IValidationMailbox, GraphValidationMailbox>();
            builder.Services.AddSingleton<ValidationMailboxExecutor>();
        }

        if (settings.BathymetricDetectionEnabled) {
            var baseAddress = settings.GetApiBaseUri();
            builder.Services.AddSingleton(_ => new BathymetricSurfaceClient(new HttpClient(CreateHandler()) {
                BaseAddress = baseAddress,
                Timeout = TimeSpan.FromMinutes(10)
            }, allowProducerWrites: false));
            builder.Services.AddSingleton<IBathyDataManager, BathyDataManager>();
            builder.Services.AddSingleton<IBathymetricSurfaceChangeDetector, BathymetricSurfaceChangeDetector>();
            builder.Services.AddSingleton<DetectBathymetricSurfaceChangesJob>();
        }

        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ProductCatalogue.Scheduler");
        if (!settings.BathymetricDetectionEnabled && !settings.EncExecutionEnabled && !settings.MailboxExecutionEnabled && !settings.MaintenanceExecutionEnabled)
            logger.LogInformation("Scheduler is configured without an execution capability.");
        await host.RunAsync();
    }

    private static HttpClientHandler CreateHandler() => new() {
        UseDefaultCredentials = true,
        AllowAutoRedirect = false,
        UseCookies = false
    };
}
