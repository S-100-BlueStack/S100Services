using ArcGIS.Core.Data;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Services.PackageManagement;
using ProductCatalogueAPI.Startup;
using Serilog;

namespace ProductCatalogueAPI.Hosting
{
    /// <summary>
    /// Registers Product Catalogue API services that depend on ArcGIS Core and the S-128 surface catalogue.
    /// </summary>
    public static class ArcGisRegistrations
    {
        /// <summary>
        /// Initializes ArcGIS Core and registers the read-only surface reader for one host process.
        /// </summary>
        /// <param name="services">The service collection that receives the Product Catalogue registrations.</param>
        /// <param name="configuration">The application configuration containing the S-128 connection settings.</param>
        /// <returns>A task that completes after the ArcGIS-backed surface reader has been initialized.</returns>
        public static async Task AddS100ProductCatalogue(
            this IServiceCollection services,
            ConfigurationManager configuration
        ) {
            S128ConnectionPrerequisite connection;
            try {
                connection = ProductCatalogueStartupPrerequisites.ValidateS128Connection(
                    configuration.GetSection("Connections")["S128Connection"]
                );
            }
            catch (Exception ex) {
                Log.Error(
                    "ArcGIS prerequisite failure type {FailureType}.", ex.GetType().Name);
                Log.Error(
                    "Product Catalogue startup prerequisite validation failed. Prerequisite: {Prerequisite}",
                    "S128Configuration"
                );
                throw ProductCatalogueStartupException.S128ConfigurationInvalid();
            }

            try {
                var reader = await S128SurfaceCatalogue.OpenAsync(() => {
                    return connection.ConnectionType switch {
                        S128ConnectionType.EnterpriseGeodatabase => new Geodatabase(
                            new DatabaseConnectionFile(new Uri(connection.Path))
                        ),
                        S128ConnectionType.FileGeodatabase => new Geodatabase(
                            new FileGeodatabaseConnectionPath(new Uri(connection.Path))
                        ),
                        _ => throw new InvalidOperationException("Unsupported S-128 connection type.")
                    };
                }, "S-128 surface reader");

                services.AddSingleton<IS128Catalogue>(_ => reader);
                services.AddHostedService<S128CatalogueRefreshService>(provider => new((S128SurfaceCatalogue)provider.GetRequiredService<IS128Catalogue>(),
                    provider.GetRequiredService<MembershipService>(), provider.GetRequiredService<ILogger<S128CatalogueRefreshService>>()));
                Log.Information(
                    "Read-only S-128 catalogue cache initialized. ProcessId: {ProcessId}. RefreshSeconds: {RefreshSeconds}. MaximumAgeSeconds: {MaximumAgeSeconds}.",
                    Environment.ProcessId, S128CatalogueRefreshService.RefreshInterval.TotalSeconds, S128SurfaceCatalogue.MaximumSnapshotAge.TotalSeconds
                );
            }
            catch (Exception ex) {
                Log.Error(
                    "ArcGIS prerequisite failure type {FailureType}.", ex.GetType().Name);
                Log.Error(
                    "Required Product Catalogue initialization failed. Prerequisite: {Prerequisite}",
                    "ArcGISProductManager"
                );
                throw ProductCatalogueStartupException.ProductManagerInitializationFailed();
            }
        }
    }
}
