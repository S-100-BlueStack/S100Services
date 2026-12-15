using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Options;

using ProductCatalogueAPI.Production;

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
        services.AddSingleton<PackageStore>();
        services.AddScoped<PackageWorkflow>();
        services.AddHostedService<LeaseRecovery>();
        return services;
    }
}
