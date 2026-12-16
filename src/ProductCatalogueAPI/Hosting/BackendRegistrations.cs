using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Artifacts;
using ProductCatalogueAPI.Services.Dashboard;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.PackageManagement;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Hosting;

/// <summary>Registers API-owned persistence, authorization-independent domain services and reconciliation.</summary>
public static class BackendRegistrations
{
    /// <summary>Registers the HTTP backend without starting an execution server or contacting providers.</summary>
    public static IServiceCollection AddProductCatalogueBackend(this IServiceCollection services, IConfiguration configuration) {
        services.AddSingleton<IValidateOptions<SendToIcEncOptions>, SendToIcEncOptionsValidator>();
        services.AddOptions<SendToIcEncOptions>().Bind(configuration.GetSection(SendToIcEncOptions.SectionName)).ValidateOnStart();
        services.AddOptions<SendToIcEncOptions>(SendToIcEncOptions.BathymetricSectionName)
            .Bind(configuration.GetSection(SendToIcEncOptions.BathymetricSectionName)).ValidateOnStart();
        services.AddSingleton(new DbConnectionFactory(configuration));
        services.AddSingleton<WorkflowDatabase>();
        services.AddSingleton<MembershipService>();
        services.AddScoped<PackageService>();
        services.AddScoped<DetectionService>();
        services.AddScoped<ExportService>();
        services.AddScoped<DistributionService>();
        services.AddScoped<RegistrationService>();
        services.AddScoped<JobService>();
        services.AddScoped<JobReceiptService>();
        services.AddScoped<JobCompletionService>();
        services.AddScoped<ArtifactService>();
        services.AddScoped<ArtifactValidator>();
        services.AddScoped<DashboardService>();
        services.AddHostedService<LeaseRecovery>();
        return services;
    }
}
