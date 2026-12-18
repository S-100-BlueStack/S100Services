using ProductCatalogue.Contracts;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Controllers;
using ProductCatalogueAPI.Options;

namespace TestProductCatalogueAPI.Unit.Api
{
    public class LookupControllerTests
    {
        [Fact]
        [Trait("Package", "PC-006")]
        public void DisabledCapabilityIsBackendOwnedAndIncludesSafeReason() {
            var result = Assert.IsType<OkObjectResult>(Controller(SendToIcEncMode.Disabled).GetCapabilities());
            var response = Assert.IsType<ProductCatalogueCapabilitiesResponse>(result.Value);

            Assert.Equal("Disabled", response.SendToIcEnc.Mode);
            Assert.False(response.SendToIcEnc.Available);
            Assert.Equal("Publication is disabled.", response.SendToIcEnc.Reason);
        }

        /// <summary>Simulation is advertised as available without claiming live distributor access.</summary>
        [Fact]
        public void SimulationCapabilityIsAvailable() {
            var result = Assert.IsType<OkObjectResult>(Controller(SendToIcEncMode.Simulation).GetCapabilities());
            var response = Assert.IsType<ProductCatalogueCapabilitiesResponse>(result.Value);
            Assert.Equal("Simulation", response.SendToIcEnc.Mode);
            Assert.True(response.SendToIcEnc.Available);
            Assert.Null(response.SendToIcEnc.Reason);
        }

        /// <summary>The product lookup exposes workflow capabilities without catalogue or execution-host details.</summary>
        [Theory]
        [InlineData(SendToIcEncMode.Disabled, false)]
        [InlineData(SendToIcEncMode.Simulation, true)]
        [InlineData(SendToIcEncMode.Live, true)]
        public void ProductSpecificationsExposeOnlyWorkflowCapabilities(SendToIcEncMode mode, bool bathymetricPublication) {
            var result = Assert.IsType<OkObjectResult>(Controller(mode).GetProductSpecifications());
            var specifications = JsonSerializer.SerializeToElement(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).EnumerateArray().ToArray();
            var names = specifications.Select(specification => specification.GetProperty("name").GetString()).ToArray();

            Assert.Equal(new[] { "S-57", "S-101", "S-102", "S-122" }, names);
            foreach (var specification in specifications) {
                var fields = specification.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                Assert.Equal(new[] { "export", "name", "publication", "validation" }, fields);
            }
            Assert.Equal(bathymetricPublication, specifications.Single(specification => specification.GetProperty("name").GetString() == "S-102").GetProperty("publication").GetBoolean());
        }

        /// <summary>Only the development host can enable synthetic distributor decisions in the development deployment.</summary>
        [Theory]
        [InlineData("Development", true)]
        [InlineData("Production", false)]
        [InlineData("Staging", false)]
        public void SimulationRequiresDevelopment(string environment, bool allowed) {
            var validator = new SendToIcEncOptionsValidator(new TestEnvironment { EnvironmentName = environment });
            Assert.Equal(allowed, validator.Validate(null, new SendToIcEncOptions { Mode = SendToIcEncMode.Simulation }).Succeeded);
            Assert.True(validator.Validate(null, new SendToIcEncOptions { Mode = SendToIcEncMode.Live }).Succeeded);
        }

        private sealed class TestEnvironment : IHostEnvironment
        {
            public string EnvironmentName { get; set; } = "Production";
            public string ApplicationName { get; set; } = "Tests";
            public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        }

        private static LookupController Controller(SendToIcEncMode mode) => new(
            new StaticOptionsMonitor<SendToIcEncOptions>(new SendToIcEncOptions { Mode = mode })
        );

        private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
        {
            public T CurrentValue => value;
            public T Get(string? name) => value;
            public IDisposable? OnChange(Action<T, string?> listener) => null;
        }
    }
}
