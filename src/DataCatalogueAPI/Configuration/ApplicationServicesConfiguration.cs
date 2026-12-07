using DataCatalague.Api.Repositories;
using Eventuous;
using System.Text.Json.Serialization;

namespace DataCatalague.Api.Configuration;

/// <summary>
/// Registers the application's own services and the MVC infrastructure.
/// </summary>
public static class ApplicationServicesConfiguration
{
    /// <summary>
    /// Adds controllers, RFC 9457 problem details, health checks and the domain services.
    /// </summary>
    /// <param name="services">The service collection to add the services to.</param>
    /// <returns>The same <paramref name="services"/> instance, to allow chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="services"/> is <see langword="null"/>.
    /// </exception>
    public static IServiceCollection AddApplicationServices(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddControllers(options => {
                options.InputFormatters.Insert(0, new PackageEditInputFormatter());
                options.InputFormatters.Insert(0, new PackageGeometryEditInputFormatter());
            })
            .AddControllersAsServices()
            .AddJsonOptions(options => {
                options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            });

        // Produces consistent ProblemDetails payloads for error responses, including the
        // 400 responses that API versioning itself generates for unsupported versions.
        services.AddProblemDetails();

        services.AddHealthChecks();
        services.AddCatalogueMcp();
        services.AddTransient<DataCatalague.Api.Services.PackageGeometryService>();
        services.AddTransient<DataCatalague.Api.Services.PackageGeometryEditorService>();
        services.AddTransient<DataCatalague.Api.Services.PackageHistoryService>();
        services.AddTransient<DataCatalague.Api.Services.PackageEditorService>();
        services.AddTransient<DataCatalague.Api.Services.PackageCommentService>();
        services.AddSingleton<DataCatalague.Api.Services.IActorProfileDirectory, DataCatalague.Api.Services.ActiveDirectoryActorProfileDirectory>();
        services.AddSingleton<DataCatalague.Api.Services.ActorProfileService>();
        services.AddTransient<DataCatalague.Api.Services.PackageCreationService>();
        services.AddTransient<DataCatalague.Api.Services.DispatcherResourceService>();
        services.AddSingleton<DataCatalague.Api.Services.PackageIdentityService>();
        services.AddSingleton<DataCatalague.Api.Services.WorkspacePackageReadBatcher>();
        services.AddTransient<DataCatalague.Api.Services.WorkspaceService>();
        services.AddSingleton<PipelineAssignmentIndex>();
        services.AddTransient<DataCatalague.Api.Services.PipelineAssignmentService>();
        services.AddTransient<DataCatalague.Api.Services.WorkspaceQueryService>();

        //services.AddSingleton<IDataRepository, InMemoryProductRepository>();
        // The shared in-memory event store is registered in Program.cs.

        //services.AddSingleton<IProductRepository, InMemoryProductRepository>();

        return services;
    }
}
