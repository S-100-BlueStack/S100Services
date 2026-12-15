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
        public void ExportFormatsExposeCanonicalStringMetadataWithoutNumericIdsOrBoth() {
            var controller = Controller(SendToIcEncMode.Disabled);
            var result = Assert.IsType<OkObjectResult>(controller.GetExportFormats());
            var json = JsonSerializer.Serialize(result.Value);
            using var document = JsonDocument.Parse(json);

            var items = document.RootElement.EnumerateArray().ToArray();
            Assert.Equal(2, items.Length);
            Assert.Equal(new[] { "S-57", "S-101" }, items.Select(item => item.GetProperty("Name").GetString()));
            foreach (var item in items) {
                Assert.Single(item.EnumerateObject());
                Assert.False(item.TryGetProperty("Id", out _));
            }

            Assert.DoesNotContain("Both", json);
        }

        [Fact]
        public void PackageLayersExposeEncAsTheCurrentAoiLayer() {
            var result = Assert.IsType<OkObjectResult>(Controller(SendToIcEncMode.Disabled).GetPackageLayers());
            var json = JsonSerializer.Serialize(result.Value);
            Assert.Contains("\"Name\":\"ENC\"", json);
        }

        [Fact]
        public void LegacyFrozenStateIsPresentedAsHold() {
            var result = Assert.IsType<OkObjectResult>(Controller(SendToIcEncMode.Disabled).GetProductStates());
            var json = JsonSerializer.Serialize(result.Value);
            using var document = JsonDocument.Parse(json);
            Assert.Contains(document.RootElement.EnumerateArray(), item => item.GetProperty("Id").GetInt32() == 5 && item.GetProperty("Name").GetString() == "Hold");
        }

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
