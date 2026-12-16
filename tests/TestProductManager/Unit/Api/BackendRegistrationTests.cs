using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Controllers;
using ProductCatalogueAPI.Hosting;

namespace TestProductCatalogueAPI.Unit.Api;

/// <summary>Validate the actual API registrations without opening SQL connections or starting CoreHost.</summary>
public sealed class BackendRegistrationTests
{
    /// <summary>Missing dependencies, cycles and scoped services captured by singletons must fail composition.</summary>
    [Fact]
    public void ControllerAndWorkerDependenciesFormAValidGraph() {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHostEnvironment>(_ => throw new InvalidOperationException("No host required."));
        services.AddSingleton<IS128Catalogue>(_ => throw new InvalidOperationException("No native reader required."));
        services.AddProductCatalogueBackend(configuration);
        var controllers = typeof(PackageController).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(ControllerBase).IsAssignableFrom(type)).ToArray();
        Assert.NotEmpty(controllers);
        foreach (var controller in controllers) {
            var parameters = controller.GetConstructors().SelectMany(ctor => ctor.GetParameters());
            Assert.DoesNotContain(parameters, p => p.ParameterType.Namespace?.StartsWith("ProductCatalogueAPI.Data.", StringComparison.Ordinal) == true);
            services.AddTransient(controller);
        }
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
