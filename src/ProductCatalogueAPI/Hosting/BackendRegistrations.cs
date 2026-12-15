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
        services.AddScoped<IcEncDeliveryRepository>();
        services.AddScoped<ScheduledPublication>();
        services.AddScoped<AcceptedEncPublicationWorkflow>();
        services.AddScoped<AcceptedBathymetricPublicationWorkflow>();
        services.AddScoped<ScheduledEncWorkflow>();
        services.AddScoped<CandidateDiscard>();
        services.AddSingleton(new DbConnectionFactory(configuration));
        services.AddScoped<BathymetricSurfaceService>();
        services.AddScoped<EncPackageControls>();
        services.AddScoped<ProductActionService>();
        services.AddScoped<ScheduledBathymetricWorkflow>();
        services.AddScoped<ProductRepository>();
        services.AddScoped<IProductRepository>(provider => provider.GetRequiredService<ProductRepository>());
        services.AddScoped<IDashboardReportingRepository, SqlDashboardReportingRepository>();
        services.AddScoped<IProductWorkflowRepository>(provider => provider.GetRequiredService<ProductRepository>());
        services.AddScoped<IEncPackageRepository, EncPackageRepository>();
        services.AddScoped<IEncPackageAcknowledgementRepository, EncPackageAcknowledgementRepository>();
        services.AddScoped<IcEncAcknowledgementService>();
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
