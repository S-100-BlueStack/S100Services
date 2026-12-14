using ProductCatalogueAPI.Catalogue;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using ArcGIS.Core.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Controllers;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Export;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;
using S100FC;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace TestProductCatalogueAPI.Unit.Api
{
    public class ElectronicProductsAoiProfilingTests
    {
        [Fact]
        public async Task EncResponsesIncludeBothCurrentProductVersionsWithoutCandidates() {
            const string s101Name = "101DK001GSOUT";
            var s57Name = $"57{s101Name}";
            var s101 = CreateElectronicProduct(s101Name, 90_000, 1);
            s101.editionNumber = 3;
            s101.updateNumber = 2;
            s101.issueDate = new DateOnly(2026, 9, 20);
            var s57 = CreateElectronicProduct(s57Name, 90_000, 1, "S-57");
            s57.editionNumber = 4;
            s57.updateNumber = 1;
            s57.issueDate = new DateOnly(2026, 8, 15);
            var products = new FakeElectronicProductManager(
                new Dictionary<string, string> { [s101Name] = "{\"rings\":[]}" },
                new Dictionary<string, ElectronicProduct> { [s101Name] = s101, [s57Name] = s57 });
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var productManager = products;
            var workflows = new InMemoryProductRepository();
            // Product detail uses a single lookup; the AOI-only recording repository
            // intentionally rejects that method to enforce batch reads.
            var detailController = new ProductController(new RecordingLogger<ProductController>(), cache,
                productManager, workflows, workflows) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            var controller = new ProductController(new RecordingLogger<ProductController>(), cache,
                productManager, new RecordingProductRepository(new Dictionary<string, ProductRecord?>()), workflows) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var detail = Assert.IsType<ApiResponse<ProductResponse>>(Assert.IsType<OkObjectResult>(await detailController.GetElectronicProduct(s101Name)).Value).Data!;
            Assert.Equal(2, detail.Members.Count);
            Assert.All(detail.Members, member => Assert.Null(member.CandidateEdition));
            var serialized = System.Text.Json.JsonSerializer.SerializeToElement(detail, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            Assert.False(serialized.TryGetProperty("edition", out _));
            Assert.False(serialized.TryGetProperty("update", out _));
            Assert.False(serialized.TryGetProperty("package", out _));
            Assert.False(serialized.TryGetProperty("exports", out _));
            Assert.False(serialized.TryGetProperty("s101", out _));
            Assert.False(serialized.TryGetProperty("s57", out _));
            Assert.Equal(2, serialized.GetProperty("members").GetArrayLength());
            var s57Detail = Assert.Single(detail.Members, member => member.ProductSpecification == "S-57");
            var s101Detail = Assert.Single(detail.Members, member => member.ProductSpecification == "S-101");
            Assert.Equal(s57Name, s57Detail.DatasetName);
            Assert.Equal(4, s57Detail.CurrentEdition);
            Assert.Equal(1, s57Detail.CurrentUpdate);
            Assert.Equal(new DateOnly(2026, 8, 15), s57Detail.IssueDate);
            Assert.Equal(s101Name, s101Detail.DatasetName);
            Assert.Equal(3, s101Detail.CurrentEdition);
            Assert.Equal(2, s101Detail.CurrentUpdate);
            Assert.Equal(new DateOnly(2026, 9, 20), s101Detail.IssueDate);

            var aoi = Assert.Single(Assert.IsType<List<AOIResponse>>(Assert.IsType<OkObjectResult>(await controller.GetAllElectronicProductsAOI()).Value));
            Assert.Equal(4, aoi.Attributes?.Package?.S57.CurrentEdition);
            Assert.Equal(1, aoi.Attributes?.Package?.S57.CurrentUpdate);
            Assert.Equal(new DateOnly(2026, 8, 15), aoi.Attributes?.Package?.S57.IssueDate);
            Assert.Equal(3, aoi.Attributes?.Package?.S101.CurrentEdition);
            Assert.Equal(2, aoi.Attributes?.Package?.S101.CurrentUpdate);
            Assert.Equal(new DateOnly(2026, 9, 20), aoi.Attributes?.Package?.S101.IssueDate);
        }

        [Fact]
        public async Task TargetedEncStatusMatchesGlobalStatusWithoutGeometryOrArcGisBoundaryReads()
        {
            const string sourceName = "101DK001GSOUT";
            var s57Name = $"57{sourceName}";
            var productManager = new FakeElectronicProductManager(
                new Dictionary<string, string> { [sourceName] = "{\"rings\":[]}" },
                new Dictionary<string, ElectronicProduct> {
                    [sourceName] = CreateElectronicProduct(sourceName, 90_000, 1),
                    [s57Name] = CreateElectronicProduct(s57Name, 90_000, 1, "S-57")
                });
            var workflows = new InMemoryProductRepository();
            var s101 = await workflows.GetOrCreateTrackAsync(sourceName, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 0, 0);
            await workflows.GetOrCreateTrackAsync(s57Name, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 1, 0);
            await workflows.SetStateAsync(s101.Id, ProductState.Error, "system", DateTime.UtcNow, "VALIDATION", "S-101 failed.");
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(new RecordingLogger<ProductController>(), cache,
                productManager, workflows, workflows) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var global = Assert.Single(Assert.IsType<List<AOIResponse>>(
                Assert.IsType<OkObjectResult>(await controller.GetAllElectronicProductsAOI()).Value));
            var result = Assert.IsType<ApiResponse<Attributes>>(
                Assert.IsType<OkObjectResult>(await controller.GetElectronicProductPackageStatus(sourceName, CancellationToken.None)).Value);
            Assert.Equal(global.Attributes?.Status, result.Data?.Status);
            Assert.Equal(global.Attributes?.Package?.Status, result.Data?.Package?.Status);
            Assert.Equal(global.Attributes?.Package?.S101.Status, result.Data?.Package?.S101.Status);
            Assert.Equal(global.Attributes?.Package?.S57.Status, result.Data?.Package?.S57.Status);
            var detailResult = Assert.IsType<ApiResponse<ProductResponse>>(Assert.IsType<OkObjectResult>(await controller.GetElectronicProduct(sourceName)).Value);
            Assert.Equal(result.Data?.Package?.S101.Status, Assert.Single(detailResult.Data!.Members, member => member.ProductSpecification == "S-101").Status);
            Assert.Equal(result.Data?.Package?.S57?.Status, Assert.Single(detailResult.Data!.Members, member => member.ProductSpecification == "S-57").Status);
            Assert.Equal(result.Data?.Status, detailResult.Data?.Status);
            Assert.Equal(result.Data?.ErrorMessage, detailResult.Data?.ErrorMessage);
            Assert.False(result.Data!.Package!.HasActivePackage);
            Assert.Equal(0, productManager.TargetedBoundaryCallCount);
            Assert.Equal(1, productManager.BulkAoiCallCount);
        }

        [Fact]
        public async Task ProductDetailDoesNotShowDiscardedPublishedTrackAsAnExport() {
            const string sourceName = "101DK001GSOUT";
            var s57Name = $"57{sourceName}";
            var products = new FakeElectronicProductManager(
                new Dictionary<string, string>(),
                new Dictionary<string, ElectronicProduct> { [sourceName] = CreateElectronicProduct(sourceName, 90_000, 1) });
            var workflows = new InMemoryProductRepository();
            var s57 = await workflows.GetOrCreateTrackAsync(s57Name, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 4, 0);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(new RecordingLogger<ProductController>(), cache,
                products, workflows, workflows) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var withoutCandidate = await controller.GetElectronicProduct(sourceName);
            var initial = Assert.IsType<ApiResponse<ProductResponse>>(Assert.IsType<OkObjectResult>(withoutCandidate).Value);
            Assert.All(initial.Data!.Members, member => Assert.Null(member.CandidateEdition));

            await workflows.BeginExportAsync(s57.Id, 5, 0, "operator", DateTime.UtcNow);
            var withCandidate = await controller.GetElectronicProduct(sourceName);
            var active = Assert.IsType<ApiResponse<ProductResponse>>(Assert.IsType<OkObjectResult>(withCandidate).Value);
            var s57Export = Assert.Single(active.Data!.Members, member => member.CandidateEdition.HasValue);
            Assert.Equal("S-57", s57Export.ProductSpecification);
            Assert.Equal(5, s57Export.CandidateEdition);

            await workflows.SetStateAsync(s57.Id, ProductState.ReadyForDistribution, "operator", DateTime.UtcNow);
            await workflows.DiscardCandidateAsync(s57.Id, "operator", DateTime.UtcNow);
            var afterDiscard = await controller.GetElectronicProduct(sourceName);
            var discarded = Assert.IsType<ApiResponse<ProductResponse>>(Assert.IsType<OkObjectResult>(afterDiscard).Value);
            Assert.All(discarded.Data!.Members, member => Assert.Null(member.CandidateEdition));
        }

        [Fact]
        public async Task ProductDetailIdentifiesS101CandidateByItsSpecificProductType() {
            const string sourceName = "101DK001GSOUT";
            var products = new FakeElectronicProductManager(
                new Dictionary<string, string>(),
                new Dictionary<string, ElectronicProduct> { [sourceName] = CreateElectronicProduct(sourceName, 90_000, 1) });
            var workflows = new InMemoryProductRepository();
            var s101 = await workflows.GetOrCreateTrackAsync(sourceName, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 4, 0);
            await workflows.BeginExportAsync(s101.Id, 5, 0, "operator", DateTime.UtcNow);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(new RecordingLogger<ProductController>(), cache,
                products, workflows, workflows) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var result = await controller.GetElectronicProduct(sourceName);
            var response = Assert.IsType<ApiResponse<ProductResponse>>(Assert.IsType<OkObjectResult>(result).Value);

            Assert.Equal("S-101", Assert.Single(response.Data!.Members, member => member.CandidateEdition.HasValue).ProductSpecification);
        }

        [Fact]
        public async Task GlobalAoiShowsS101FailureOnThePackageWhenS57Succeeded() {
            const string datasetName = "101DK0000001E";
            var products = new FakeElectronicProductManager(
                new Dictionary<string, string> { [datasetName] = "{\"rings\":[]}" },
                new Dictionary<string, ElectronicProduct> { [datasetName] = CreateElectronicProduct(datasetName, 90_000, 3) });
            var tracks = new InMemoryProductRepository();
            var s101 = await tracks.GetOrCreateTrackAsync(datasetName, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 1, 0);
            var s57 = await tracks.GetOrCreateTrackAsync($"57{datasetName}", ProductSpecification.S57, ExportEngineKind.IsoIec8211, 1, 0);
            await tracks.SetStateAsync(s101.Id, ProductState.Error, "system", DateTime.UtcNow, "SEVENCS_VALIDATION_FAILED", "SevenCs found 2 critical findings.");
            await tracks.SetStateAsync(s57.Id, ProductState.ReadyForDistribution, "system", DateTime.UtcNow);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(new RecordingLogger<ProductController>(), cache,
                products, new RecordingProductRepository(new Dictionary<string, ProductRecord?>()), tracks) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var result = await controller.GetAllElectronicProductsAOI();

            var response = Assert.Single(Assert.IsType<List<AOIResponse>>(Assert.IsType<OkObjectResult>(result).Value));
            Assert.Equal(EncPackageStatus.Error, response.Attributes?.Package?.Status);
            Assert.Equal("SevenCs found 2 critical findings.", response.Attributes?.Package?.ErrorMessage);
            Assert.Equal(response.Attributes?.Package?.ErrorMessage, response.Attributes?.ErrorMessage);
        }

        [Fact]
        public async Task GlobalAoiActionPreservesResponseContractAndLogsProfilingMetrics() {
            const string firstDatasetName = "101DK0000001E";
            const string secondDatasetName = "101DK0000002E";
            const string missingDatasetName = "101DK0000003E";
            const string requestId = "be-103-test-request";

            var electronicProductManager = new FakeElectronicProductManager(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    [firstDatasetName] = "{\"rings\":[[[10,55],[11,55],[11,56],[10,56],[10,55]]],\"spatialReference\":{\"wkid\":4326}}",
                    [secondDatasetName] = "{\"rings\":[[[11,55],[12,55],[12,56],[11,56],[11,55]]],\"spatialReference\":{\"wkid\":4326}}",
                    [missingDatasetName] = "{\"rings\":[[[12,55],[13,55],[13,56],[12,56],[12,55]]],\"spatialReference\":{\"wkid\":4326}}",
                },
                new Dictionary<string, ElectronicProduct>(StringComparer.OrdinalIgnoreCase) {
                    [firstDatasetName] = CreateElectronicProduct(firstDatasetName, 22_000, 4),
                    [secondDatasetName] = CreateElectronicProduct(secondDatasetName, 45_000, 3),
                }
            );
            var repository = new RecordingProductRepository(new Dictionary<string, ProductRecord?>(StringComparer.OrdinalIgnoreCase) {
                [firstDatasetName] = new ProductRecord {
                    Name = firstDatasetName,
                    State = ProductState.Frozen,
                },
                [secondDatasetName] = null,
            });
            var logger = new RecordingLogger<ProductController>();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(
                logger,
                cache,
                electronicProductManager,
                repository,
                new InMemoryProductRepository()
            );
            var httpContext = new DefaultHttpContext {
                TraceIdentifier = requestId,
            };
            controller.ControllerContext = new ControllerContext {
                HttpContext = httpContext,
                RouteData = new RouteData(),
                ActionDescriptor = new ControllerActionDescriptor()
            };

            using var activity = new Activity("BE-103 AOI profiling test")
                .SetIdFormat(ActivityIdFormat.W3C)
                .Start();
            var expectedCorrelationId = activity.TraceId.ToString();

            var actionResult = await controller.GetAllElectronicProductsAOI();

            var okResult = Assert.IsType<OkObjectResult>(actionResult);
            var responses = Assert.IsType<List<AOIResponse>>(okResult.Value);
            Assert.Equal(2, responses.Count);

            var firstResponse = Assert.Single(
                responses.Where(response => response.Attributes?.DatasetName == firstDatasetName)
            );
            Assert.Equal(electronicProductManager.Aois[firstDatasetName], firstResponse.Geometry);
            Assert.Equal(ProductStatus.Idle, firstResponse.Attributes?.Status);
            Assert.Equal(22_000, firstResponse.Attributes?.DisplayScale);
            Assert.Equal(4, firstResponse.Attributes?.UsageBand);
            Assert.Equal(PackageLayer.ENC, firstResponse.Attributes?.Package?.Layer);
            Assert.Equal($"57{firstDatasetName}", firstResponse.Attributes?.Package?.S57.DatasetName);
            Assert.Equal(firstDatasetName, firstResponse.Attributes?.Package?.S101.DatasetName);

            var secondResponse = Assert.Single(
                responses.Where(response => response.Attributes?.DatasetName == secondDatasetName)
            );
            Assert.Equal(electronicProductManager.Aois[secondDatasetName], secondResponse.Geometry);
            Assert.Equal(ProductStatus.Idle, secondResponse.Attributes?.Status);
            Assert.Equal(45_000, secondResponse.Attributes?.DisplayScale);
            Assert.Equal(3, secondResponse.Attributes?.UsageBand);

            Assert.Equal(0, repository.BatchCallCount);
            Assert.Empty(repository.RequestedNames);

            var completionEntry = Assert.Single(
                logger.Entries.Where(entry => entry.Properties.ContainsKey("ControllerDurationMs"))
            );
            Assert.Equal(requestId, Assert.IsType<string>(completionEntry.Properties["RequestId"]));
            Assert.Equal(expectedCorrelationId, Assert.IsType<string>(completionEntry.Properties["CorrelationId"]));
            Assert.True(Assert.IsType<bool>(completionEntry.Properties["Success"]));
            Assert.Equal(1, Assert.IsType<int>(completionEntry.Properties["RepositoryCallCount"]));
            Assert.Equal(3, Assert.IsType<int>(completionEntry.Properties["ProductCount"]));
            Assert.Equal(3, Assert.IsType<int>(completionEntry.Properties["GeometryCount"]));
            Assert.Equal(2, Assert.IsType<int>(completionEntry.Properties["ResponseItemCount"]));
            Assert.Equal(1, Assert.IsType<int>(completionEntry.Properties["SkippedProductCount"]));
            Assert.Equal("Miss", Assert.IsType<string>(completionEntry.Properties["CacheState"]));
            Assert.True(Assert.IsType<double>(completionEntry.Properties["ControllerDurationMs"]) >= 0d);
            Assert.True(Assert.IsType<double>(completionEntry.Properties["GeometryRetrievalMs"]) >= 0d);
            Assert.True(Assert.IsType<double>(completionEntry.Properties["ProductStateRetrievalMs"]) >= 0d);
            Assert.True(Assert.IsType<double>(completionEntry.Properties["MappingMs"]) >= 0d);
        }

        [Fact]
        public async Task StandaloneS101FootprintAndStatusRetainCatalogueMetadata() {
            const string name = "101DK0000001E";
            const string geometry = "{\"rings\":[]}";
            var catalogue = new FakeElectronicProductManager(new() { [name] = geometry },
                new() { [name] = CreateElectronicProduct(name, 90_000, 3) }, mapped: false);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(new RecordingLogger<ProductController>(), cache, catalogue,
                new RecordingProductRepository(new()), new InMemoryProductRepository()) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var aois = Assert.IsType<List<AOIResponse>>(Assert.IsType<OkObjectResult>(await controller.GetAllElectronicProductsAOI()).Value);
            var aoi = Assert.Single(aois);
            Assert.Equal(geometry, aoi.Geometry);
            Assert.NotNull(aoi.Attributes);
            Assert.False(aoi.Attributes.PairedActionsAvailable);
            Assert.Null(aoi.Attributes.Package);
            var status = Assert.IsType<ApiResponse<Attributes>>(
                Assert.IsType<OkObjectResult>(await controller.GetElectronicProductPackageStatus(name, default)).Value).Data;
            Assert.Equal(name, status!.DatasetName);
            Assert.False(status.PairedActionsAvailable);
        }

        [Fact]
        public async Task GlobalAoiActionCachesGeometryLookupPerProductSpecification() {
            const string datasetName = "101DK0000001E";
            var electronicProductManager = new FakeElectronicProductManager(
                new Dictionary<string, string> { [datasetName] = "{\"rings\":[]}" },
                new Dictionary<string, ElectronicProduct> { [datasetName] = CreateElectronicProduct(datasetName, 90_000, 3) }
            );
            var logger = new RecordingLogger<ProductController>();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(
                logger,
                cache,
                electronicProductManager,
                new RecordingProductRepository(new Dictionary<string, ProductRecord?>()),
                new InMemoryProductRepository()
            ) {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            await controller.GetAllElectronicProductsAOI();
            await controller.GetAllElectronicProductsAOI();

            Assert.Equal(1, electronicProductManager.BulkAoiCallCount);
            var cacheStates = logger.Entries
                .Where(entry => entry.Properties.ContainsKey("CacheState"))
                .Select(entry => Assert.IsType<string>(entry.Properties["CacheState"]))
                .ToArray();
            Assert.Equal(new[] { "Miss", "Hit" }, cacheStates);
        }

        [Fact]
        public async Task GlobalAoiActionRejectsObsoleteProductSpecificationFilter() {
            const string datasetName = "DK3AA01";
            var electronicProductManager = new FakeElectronicProductManager(
                new Dictionary<string, string> { [datasetName] = "{\"rings\":[]}" },
                new Dictionary<string, ElectronicProduct> { [datasetName] = CreateElectronicProduct(datasetName, 90_000, 3, "S-57") }
            );
            var repository = new RecordingProductRepository(new Dictionary<string, ProductRecord?> {
                [datasetName] = new ProductRecord { Name = datasetName, ProductSpecification = "S57", State = ProductState.Error, ErrorMessage = "IC-ENC rejected the dataset." }
            });
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(
                new RecordingLogger<ProductController>(),
                cache,
                electronicProductManager,
                repository,
                new InMemoryProductRepository()
            );
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            var result = await controller.GetAllElectronicProductsAOI("S57");

            Assert.IsType<BadRequestObjectResult>(result);
            Assert.Equal(0, electronicProductManager.BulkAoiCallCount);
        }

        [Fact]
        public async Task TargetedAoiActionReturnsSourceAwareProductWithoutGlobalAoiScan() {
            const string datasetName = "DK3AA01";
            const string boundary = "{\"rings\":[[[10,55],[11,55],[11,56],[10,56],[10,55]]],\"spatialReference\":{\"wkid\":4326}}";
            var electronicProductManager = new FakeElectronicProductManager(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [datasetName] = boundary },
                new Dictionary<string, ElectronicProduct>(StringComparer.OrdinalIgnoreCase) {
                    [datasetName] = CreateElectronicProduct(datasetName, 90_000, 3, "S-57")
                }
            );
            var repository = new RecordingProductRepository(new Dictionary<string, ProductRecord?>(StringComparer.OrdinalIgnoreCase) {
                [datasetName] = new ProductRecord {
                    Name = datasetName,
                    ProductSpecification = "S57",
                    State = ProductState.Error,
                    ErrorMessage = "Validation failed."
                }
            });
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(
                new RecordingLogger<ProductController>(),
                cache,
                electronicProductManager,
                repository,
                new InMemoryProductRepository()
            );
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            var result = await controller.GetElectronicProductAoi(datasetName);

            var response = Assert.IsType<ApiResponse<AOIResponse>>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.True(response.Success);
            Assert.Equal(1, response.TotalHits);
            Assert.Equal(boundary, response.Data?.Geometry);
            Assert.Equal(datasetName, response.Data?.Attributes?.DatasetName);
            Assert.Equal("S-57", response.Data?.Attributes?.ProductSpecification);
            Assert.Equal(ProductStatus.Error, response.Data?.Attributes?.Status);
            Assert.Equal(PublicExportError.GenericMessage, response.Data?.Attributes?.ErrorMessage);
            Assert.Equal(0, electronicProductManager.BulkAoiCallCount);
            Assert.Equal(1, electronicProductManager.TargetedBoundaryCallCount);
            Assert.Equal(1, repository.BatchCallCount);
            Assert.Equal(ProductSpecification.S57, repository.RequestedProductSpecification);
            Assert.Equal(new[] { datasetName }, repository.RequestedNames);
        }

        /// <summary>Queries the exact bathymetric Surface footprint without loading the complete AOI layer.</summary>
        [Theory]
        [InlineData("S-102")]
        [InlineData("S102")]
        public async Task BathymetricAoiUsesTheExactSurfaceFootprint(string requestedSpecification) {
            const string name = "102DK00TEST";
            const string footprint = "{\"rings\":[]}";
            var catalogue = new FakeElectronicProductManager(new() { [name] = footprint },
                new() { [name] = CreateElectronicProduct(name, 90_000, 3, "S-102") });
            var repository = new RecordingProductRepository(new() { [name] = new ProductRecord {
                Name = name, ProductSpecification = "S102", State = ProductState.ChangesDetected
            } });
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(new RecordingLogger<ProductController>(), cache, catalogue,
                repository, new InMemoryProductRepository());

            var result = await controller.GetElectronicProductAoi(name, productSpecification: requestedSpecification);
            var response = Assert.IsType<ApiResponse<AOIResponse>>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.Equal(footprint, response.Data?.Geometry);
            Assert.Equal("S-102", response.Data?.Attributes?.ProductSpecification);
            Assert.Equal(ProductStatus.ChangesDetected, response.Data?.Attributes?.Status);
            Assert.Equal(1, catalogue.TargetedBoundaryCallCount);
            Assert.Equal(0, catalogue.BulkAoiCallCount);
            Assert.Equal(ProductSpecification.S102, repository.RequestedProductSpecification);
        }

        [Fact]
        public async Task TargetedAoiActionFailsClosedWhenDatasetIdentityIsAmbiguous() {
            const string datasetName = "AMBIGUOUS";
            var electronicProductManager = new FakeElectronicProductManager(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, ElectronicProduct>(StringComparer.OrdinalIgnoreCase),
                new ProductMappingIntegrityException("Dataset identity is ambiguous.")
            );
            var repository = new RecordingProductRepository(new Dictionary<string, ProductRecord?>());
            var logger = new RecordingLogger<ProductController>();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = new ProductController(
                logger,
                cache,
                electronicProductManager,
                repository,
                new InMemoryProductRepository()
            );
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            var result = await controller.GetElectronicProductAoi(datasetName);

            var response = Assert.IsType<ApiResponse<AOIResponse>>(Assert.IsType<ConflictObjectResult>(result).Value);
            Assert.False(response.Success);
            Assert.Equal("The electronic product identity is ambiguous or invalid.", response.Message);
            Assert.Equal(0, electronicProductManager.BulkAoiCallCount);
            Assert.Equal(0, electronicProductManager.TargetedBoundaryCallCount);
            Assert.Equal(0, repository.BatchCallCount);
            Assert.Contains(
                logger.Entries,
                entry => entry.Level == LogLevel.Error && entry.Message.Contains("identity resolution failed", StringComparison.OrdinalIgnoreCase)
            );
        }

        private static ElectronicProduct CreateElectronicProduct(
            string datasetName,
            int optimumDisplayScale,
            int specificUsage,
            string productSpecification = "S-101"
        ) {
            return new ElectronicProduct {
                datasetName = datasetName,
                optimumDisplayScale = optimumDisplayScale,
                specificUsage = specificUsage,
                productSpecification = new S100FC.S128.ComplexAttributes.productSpecification { name = productSpecification },
            };
        }

        private sealed class FakeElectronicProductManager(
            Dictionary<string, string> aois,
            Dictionary<string, ElectronicProduct> products,
            ProductMappingIntegrityException? resolveExportProductError = null,
            bool mapped = true
        ) : IS128Catalogue
        {
            public IReadOnlyDictionary<string, string> Aois { get; } = aois;
            public int BulkAoiCallCount { get; private set; }
            public int TargetedBoundaryCallCount { get; private set; }
            public string OutputFolder => string.Empty;

            public ElectronicProduct? ElectronicProduct(string name, string? specification = null) {
                if (specification is not null) return FindBySpecification(name, specification);
                return products.GetValueOrDefault(name);
            }

            private ElectronicProduct? FindBySpecification(string name, string productSpecification) {
                var product = products.GetValueOrDefault(name);
                var requested = productSpecification.Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase);
                var actual = product?.productSpecification?.name?.Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase);
                return string.Equals(requested, actual, StringComparison.OrdinalIgnoreCase) ? product : null;
            }

            public ElectronicProduct? ResolveExportProduct(string name) {
                if (resolveExportProductError is not null)
                    throw resolveExportProductError;

                return products.GetValueOrDefault(name);
            }

            public ElectronicProduct? ResolveElectronicProduct(string name, string productSpecification) =>
                FindBySpecification(name, productSpecification);

            public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string productSpecification) {
                if (!mapped || !products.TryGetValue(name, out var source))
                    return [];
                if (productSpecification == "S57" && source.productSpecification?.name == "S-101")
                    return [products.GetValueOrDefault($"57{name}") ?? CreateElectronicProduct($"57{name}", Convert.ToInt32(source.optimumDisplayScale), Convert.ToInt32(source.specificUsage), "S-57")];
                if (productSpecification == "S101" && source.productSpecification?.name == "S-57")
                    return [CreateElectronicProduct($"101{name}", Convert.ToInt32(source.optimumDisplayScale), Convert.ToInt32(source.specificUsage), "S-101")];
                return [];
            }

            public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(
                string datasetName,
                string specification,
                CancellationToken cancellationToken = default
            ) {
                cancellationToken.ThrowIfCancellationRequested();
                var product = products.GetValueOrDefault(datasetName);
                return Task.FromResult(product == null
                    ? null
                    : new ElectronicProductVersion(
                        product.datasetName ?? datasetName,
                        product.editionNumber,
                        product.updateNumber
                    ));
            }

            public Task<Dictionary<string, string>> GetDatasetAOIs() {
                BulkAoiCallCount++;
                return Task.FromResult(new Dictionary<string, string>(aois, StringComparer.OrdinalIgnoreCase));
            }

            public Task<Dictionary<string, string>> GetDatasetAOIs(string productSpecification, CancellationToken token = default) {
                BulkAoiCallCount++;
                return Task.FromResult(new Dictionary<string, string>(aois, StringComparer.OrdinalIgnoreCase));
            }

            public bool IsAvailable => true;
            public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadFreshMappedEncVersionsAsync(string source, CancellationToken token) =>
                ReadMappedEncVersionsAsync(source, token);

            public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token) =>
                throw new NotSupportedException();

            public IEnumerator<string> GetEnumerator() {
                return products.Keys.GetEnumerator();
            }

            IEnumerator IEnumerable.GetEnumerator() {
                return GetEnumerator();
            }

            public Task<string?> GetDatasetBoundary(string name, string specification, CancellationToken token = default) {
                TargetedBoundaryCallCount++;
                if (!aois.TryGetValue(name, out var boundary) && (!name.StartsWith("101", StringComparison.Ordinal) || !aois.TryGetValue(name[3..], out boundary)))
                    throw new InvalidOperationException("No dataset rows found");
                return Task.FromResult<string?>(boundary);
            }
        }

        private sealed class RecordingProductRepository(
            Dictionary<string, ProductRecord?> products
        ) : IProductRepository
        {
            private readonly List<string> _requestedNames = [];

            public int BatchCallCount { get; private set; }
            public IReadOnlyList<string> RequestedNames => _requestedNames;
            public ProductSpecification? RequestedProductSpecification { get; private set; }

            public Task<ProductRecord?> GetCurrentByNameAsync(string name) {
                throw new InvalidOperationException("The global AOI action must use the batch repository method.");
            }

            public Task<IEnumerable<ProductRecord>> GetCurrentByNamesAsync(IEnumerable<string> names) {
                BatchCallCount++;
                var requestedNames = names.ToArray();
                _requestedNames.AddRange(requestedNames);

                var records = requestedNames
                    .Select(name => products.GetValueOrDefault(name))
                    .Where(product => product != null)
                    .Cast<ProductRecord>()
                    .ToArray();

                return Task.FromResult<IEnumerable<ProductRecord>>(records);
            }

            public Task<IEnumerable<ProductRecord>> GetCurrentByNamesAsync(IEnumerable<string> names, ProductSpecification productSpecification) {
                RequestedProductSpecification = productSpecification;
                return GetCurrentByNamesAsync(names);
            }

            public Task AppendAsync(
                string name,
                ProductState state,
                string productSpecification,
                uint editionNo,
                uint? updateNo,
                string? owner = null,
                byte[]? attachment = null,
                string? attachmentFileName = null,
                string? errorCode = null,
                string? errorMessage = null
            ) => throw new NotSupportedException();

            public Task<IEnumerable<ProductRecord>> GetCurrentAsync() => throw new NotSupportedException();
            public Task<DateTime?> GetLastSuccessfulRunUtcAsync(string jobName) => throw new NotSupportedException();
            public Task SetSuccessfulRunUtcAsync(string jobName, DateTime dateTime) => throw new NotSupportedException();
            public Task<string[]> GetIneligbleProductsAsync() => throw new NotSupportedException();
            public Task<string[]> GetEligibleProductsAsync() => throw new NotSupportedException();
            public Task<IEnumerable<ProductRecord>> GetHistoryByNameAsync(string name) => throw new NotSupportedException();
            public Task<IEnumerable<ProductRecord>> GetHistoryAsync(DateTime fromInclusive, DateTime toExclusive) => throw new NotSupportedException();
        }

        private sealed class RecordingLogger<T> : ILogger<T>
        {
            public List<LogEntry> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull {
                return NullScope.Instance;
            }

            public bool IsEnabled(LogLevel logLevel) {
                return true;
            }

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            ) {
                var properties = state is IEnumerable<KeyValuePair<string, object?>> values
                    ? values.ToDictionary(pair => pair.Key, pair => pair.Value)
                    : new Dictionary<string, object?>();

                Entries.Add(new LogEntry(
                    logLevel,
                    formatter(state, exception),
                    properties,
                    exception
                ));
            }
        }

        private sealed record LogEntry(
            LogLevel Level,
            string Message,
            IReadOnlyDictionary<string, object?> Properties,
            Exception? Exception
        );

        private sealed class NullScope : IDisposable
        {
            public static NullScope Instance { get; } = new();

            public void Dispose() {
            }
        }
    }
}
