using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Dashboard;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.History;
using ProductCatalogueAPI.Services.Locking;
using ProductCatalogueAPI.Services.Operations;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace ProductCatalogueAPI.Hosting;

/// <summary>Registers API-owned persistence, authorization-independent domain services and reconciliation.</summary>
public static class BackendRegistrations
{
    /// <summary>Registers the HTTP backend without starting an execution server or contacting providers.</summary>
    public static IServiceCollection AddProductCatalogueBackend(this IServiceCollection services, IConfiguration configuration) {
        services.AddSingleton<IValidateOptions<SendToIcEncOptions>, SendToIcEncOptionsValidator>();
        services.AddOptions<SendToIcEncOptions>().Bind(configuration.GetSection(SendToIcEncOptions.SectionName)).ValidateOnStart();
        services.AddScoped<IIcEncDeliveryRepository, IcEncDeliveryRepository>();
        services.AddScoped<ScheduledPublication>();
        services.AddScoped<ScheduledEncWorkflow>();
        services.AddScoped<ScheduledDiscard>();
        services.AddScoped<IEncPackageFinalizationService, EncPackageFinalizationService>();
        services.AddSingleton<DbConnectionFactory>();
        services.AddOptions<BathymetricSurfaceDeliveryOptions>()
            .Bind(configuration.GetSection(BathymetricSurfaceDeliveryOptions.SectionName));
        services.AddScoped<ProductExternalExportRepository>();
        services.AddScoped<BathymetricSurfaceService>();
        services.AddScoped<ProductRepository>();
        services.AddScoped<IProductRepository>(provider => provider.GetRequiredService<ProductRepository>());
        services.AddScoped<IDashboardReportingRepository, SqlDashboardReportingRepository>();
        services.AddScoped<IProductWorkflowRepository>(provider => provider.GetRequiredService<ProductRepository>());
        services.AddScoped<IEncPackageRepository, EncPackageRepository>();
        services.AddScoped<IEncPackageControlRepository, EncPackageControlRepository>();
        services.AddScoped<IEncPackageActionService, EncPackageActionService>();
        services.AddScoped<IEncPackageAcknowledgementRepository, EncPackageAcknowledgementRepository>();
        services.AddScoped<IcEncAcknowledgementService>();
        services.AddValidationEmailProcessing(configuration);
        services.AddScoped<IProductWorkspaceFreshnessRepository, ProductWorkspaceFreshnessRepository>();
        services.AddScoped<IProductIcEncDeliveryHistoryRepository, ProductIcEncDeliveryHistoryRepository>();
        services.AddScoped<IProductHistoryEventRepository, ProductHistoryEventRepository>();
        services.AddScoped<IProductHistoryEventService, ProductHistoryEventService>();

        services.AddSingleton<IDatasetLockService, DatasetLockService>();
        services.AddSingleton(TimeProvider.System);
        services.AddMemoryCache();
        return services;
    }
}
