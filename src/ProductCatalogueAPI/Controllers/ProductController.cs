using ProductCatalogueAPI.Services.Operations;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Locking;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ProductCatalogueAPI.Services.Detection;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Options;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using Microsoft.Extensions.Caching.Memory;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Dashboard;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.History;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;
using S100FC.S128.SimpleAttributes;
using static ProductCatalogueAPI.Contracts.ResponseTypes;
using static ProductCatalogueAPI.Services.Dashboard.DashboardTime;

namespace ProductCatalogueAPI.Controllers
{
    [Authorize("productmanager:access")]
    [ApiController]
    [Route("products")]
    public sealed partial class ProductController(ILogger<ProductController> logger, IMemoryCache cache, IS128Catalogue productManager, IProductRepository repository, IProductWorkflowRepository workflowRepository, IProductHistoryEventService historyEventService = null!, IProductWorkspaceFreshnessRepository workspaceFreshnessRepository = null!, IEncPackageRepository? packageRepository = null, IDashboardReportingRepository? dashboardReportingRepository = null, IProductIcEncDeliveryHistoryRepository? deliveryHistoryRepository = null) : ControllerBase
    {
        private const string AoiCacheKeyPrefix = "electronic-products-aoi";
        private static readonly TimeSpan AoiCacheLifetime = TimeSpan.FromMinutes(2);
        private const int WorkspaceFreshnessDatasetLimit = 50;

        private readonly ILogger<ProductController> _logger = logger;
        private readonly IS128Catalogue _electronicProductManager = productManager;
        private readonly IMemoryCache _cache = cache;
        private readonly IProductRepository _repository = repository;
        private readonly IDashboardReportingRepository? _dashboardReportingRepository = dashboardReportingRepository;
        private readonly IProductWorkflowRepository _workflowRepository = workflowRepository;
        private readonly IEncPackageRepository? _packageRepository = packageRepository;
        private readonly IProductWorkspaceFreshnessRepository? _workspaceFreshnessRepository = workspaceFreshnessRepository;

        /// <summary>
        /// Get all product names in the database.
        /// </summary>
        /// <param name="productSpecification">Optional specification filter for the dataset index.</param>
        /// <returns>A collection with all matching product names.</returns>
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status500InternalServerError, "application/json")]
        [HttpGet(Name = "GetAllElectronicProducts")]
        public IActionResult GetAllElectronicProducts([FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null)
        {
            var sw = Stopwatch.StartNew();
            var response = new ApiResponse<object>();
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
                return BadRequest("Invalid productSpecification.");
            var productNames = this._electronicProductManager
                .Where(name => selectedSpecification is null || ReadProduct(name, selectedSpecification) is not null).ToArray();

            response.Data = productNames;
            response.TotalHits = productNames.Length;
            response.DurationMs = sw.ElapsedMilliseconds;

            return this.Ok(response);
        }

        /// <summary>
        /// Gets lightweight revision tokens for open Analyze and Review workspace Products.
        /// </summary>
        /// <remarks>
        /// The endpoint reads cached S-128 Product metadata and SQL-owned workflow signals only.
        /// It deliberately does not dispatch ArcGIS work, load Product History bodies, or read artifact content.
        /// </remarks>
        [ProducesResponseType(typeof(ApiResponse<ProductWorkspaceFreshnessResponse[]>), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest, "application/json")]
        [HttpGet("workspace/freshness", Name = "GetElectronicProductWorkspaceFreshness")]
        public async Task<IActionResult> GetWorkspaceFreshness(
            [FromQuery] string[] datasetNames,
            CancellationToken cancellationToken, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null)
        {
            var sw = Stopwatch.StartNew();
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
                return BadRequest("Invalid productSpecification.");
            var names = NormalizeWorkspaceDatasetNames(datasetNames);

            if (names.Length == 0)
            {
                return BadRequest(new ApiResponse
                {
                    Success = false,
                    Message = "At least one datasetNames query parameter is required.",
                    DurationMs = sw.ElapsedMilliseconds
                });
            }

            if (names.Length > WorkspaceFreshnessDatasetLimit)
            {
                return BadRequest(new ApiResponse
                {
                    Success = false,
                    Message = $"At most {WorkspaceFreshnessDatasetLimit} datasetNames query parameters are supported.",
                    DurationMs = sw.ElapsedMilliseconds
                });
            }

            if (_workspaceFreshnessRepository is null)
                throw new InvalidOperationException("Product workspace freshness persistence is not configured.");

            var resolvedProducts = names
                .Select(name => new WorkspaceFreshnessProduct(name, ReadProduct(name, selectedSpecification)))
                .ToArray();

            var relatedNames = resolvedProducts
                .Where(item => item.Product is not null)
                .SelectMany(item => RelatedProductDatasets.GetRelatedDatasetNames(_electronicProductManager, item.Product!))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var persistedSnapshot = await _workspaceFreshnessRepository.GetSnapshotAsync(
                relatedNames,
                cancellationToken);

            var responseItems = resolvedProducts.Select(item =>
            {
                if (item.Product is null || string.IsNullOrWhiteSpace(item.Product.datasetName))
                    return new ProductWorkspaceFreshnessResponse(item.RequestedDatasetName, null, Available: false);

                var canonicalDatasetName = item.Product.datasetName.Trim();
                var relatedDatasetNames = RelatedProductDatasets.GetRelatedDatasetNames(_electronicProductManager, item.Product);
                var revision = CreateWorkspaceFreshnessRevision(
                    item.Product,
                    canonicalDatasetName,
                    relatedDatasetNames,
                    persistedSnapshot);

                return new ProductWorkspaceFreshnessResponse(canonicalDatasetName, revision, Available: true);
            }).ToArray();

            return Ok(new ApiResponse<ProductWorkspaceFreshnessResponse[]>
            {
                Data = responseItems,
                TotalHits = responseItems.Length,
                DurationMs = sw.ElapsedMilliseconds
            });
        }

        /// <summary>
        /// Gets AOIs for the selected package layer. The default layer groups the S-57 and S-101 ENC products.
        /// </summary>
        /// <param name="layer">Optional existing layer selector.</param>
        /// <param name="productSpecification">Selects the ENC layer (S-57 or S-101) or bathymetric layer (S-102).</param>
        /// <param name="bathymetricSurfaces">Projects bathymetric AOIs and their workflow state.</param>
        /// <param name="cancellationToken">Cancels waiting for the bathymetric AOIs.</param>
        /// <returns>An array of AOI geometries with attributes for the selected layer.</returns>
        [ProducesResponseType(typeof(List<AOIResponse>), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status500InternalServerError, "application/json")]
        [HttpGet("aoi")]
        public async Task<IActionResult> GetAllElectronicProductsAOI(
            [FromQuery, SwaggerAllowedValues(nameof(PackageLayer.ENC), nameof(PackageLayer.BathymetricSurface))] string? layer = null,
            [FromServices] BathymetricSurfaceService? bathymetricSurfaces = null, CancellationToken cancellationToken = default,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null)
        {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");
            if (selectedSpecification.HasValue) {
                var expectedLayer = selectedSpecification == ProductSpecification.S102 ? nameof(PackageLayer.BathymetricSurface) : nameof(PackageLayer.ENC);
                if (layer is not null && layer != expectedLayer)
                    return BadRequest("layer and productSpecification must select the same AOI layer.");
                layer = expectedLayer;
            }
            layer ??= nameof(PackageLayer.ENC);
            if (layer == nameof(PackageLayer.BathymetricSurface))
                return Ok(await (bathymetricSurfaces ?? throw new InvalidOperationException("Bathymetric surface service is unavailable.")).GetAoisAsync(cancellationToken));

            var controllerStopwatch = Stopwatch.StartNew();
            var geometryRetrievalStopwatch = new Stopwatch();
            var productStateRetrievalStopwatch = new Stopwatch();
            var mappingStopwatch = new Stopwatch();
            var requestId = HttpContext.TraceIdentifier;
            var correlationId = Activity.Current?.TraceId.ToString() ?? requestId;
            var repositoryCallCount = 0;
            var productCount = 0;
            var geometryCount = 0;
            var responseItemCount = 0;
            var skippedProductCount = 0;
            var cacheState = "None";
            var succeeded = false;

            try
            {
                if (!Enum.TryParse<PackageLayer>(layer, ignoreCase: false, out var selectedLayer) || selectedLayer != PackageLayer.ENC)
                    return BadRequest(new ApiResponse { Success = false, Message = "layer must be ENC or BathymetricSurface." });

                var cacheKey = $"{AoiCacheKeyPrefix}:{selectedLayer}";
                cacheState = _cache.TryGetValue(cacheKey, out Lazy<Task<Dictionary<string, string>>>? cachedAois)
                    ? "Hit"
                    : "Miss";

                cachedAois ??= _cache.GetOrCreate(cacheKey, entry => {
                    entry.AbsoluteExpirationRelativeToNow = AoiCacheLifetime;
                    return new Lazy<Task<Dictionary<string, string>>>(
                        () => _electronicProductManager.GetDatasetAOIs(ProductSpecification.S101.ToString()),
                        LazyThreadSafetyMode.ExecutionAndPublication);
                }) ?? throw new InvalidOperationException("Could not create the AOI cache entry.");

                Dictionary<string, string> aois;

                geometryRetrievalStopwatch.Start();
                try
                {
                    aois = await cachedAois.Value;
                }
                catch
                {
                    // Do not retain a failed ArcGIS lookup task; the next request should be able to retry.
                    _cache.Remove(cacheKey);
                    throw;
                }
                finally
                {
                    geometryRetrievalStopwatch.Stop();
                }

                productCount = aois.Count;
                geometryCount = aois.Count;

                mappingStopwatch.Start();
                var mappedProducts = new List<(string DatasetName, string Geometry, ElectronicProduct Product, ElectronicProduct? S57)>(aois.Count);

                foreach (var aoi in aois)
                {
                    var electronicProduct = _electronicProductManager.ElectronicProduct(aoi.Key, ProductSpecification.S101.ToString());

                    if (electronicProduct == null)
                    {
                        skippedProductCount++;
                        _logger.LogWarning(
                            "No electronic product found for dataset {DatasetName}. RequestId: {RequestId}. CorrelationId: {CorrelationId}",
                            aoi.Key,
                            requestId,
                            correlationId
                        );
                        continue;
                    }

                    if (!MatchesProductSpecification(electronicProduct, ProductSpecification.S101))
                        continue;

                    var relatedS57 = ResolveMappedS57(aoi.Key);
                    mappedProducts.Add((aoi.Key, aoi.Value, electronicProduct, relatedS57));
                }

                mappingStopwatch.Stop();

                var allNames = mappedProducts.SelectMany(product => product.S57?.datasetName is string name
                    ? new[] { product.DatasetName, name } : [product.DatasetName]);
                productStateRetrievalStopwatch.Start();
                repositoryCallCount = _packageRepository is null ? 1 : 2;
                var tracks = await _workflowRepository.GetTracksByNamesAsync(allNames, cancellationToken);
                var tracksByName = tracks.GroupBy(track => track.DatasetName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
                var packages = _packageRepository is null
                    ? new Dictionary<string, EncPackage>(StringComparer.OrdinalIgnoreCase)
                    : await _packageRepository.GetActiveAsync(mappedProducts.Select(product => product.DatasetName), includeSourceYaml: false);
                productStateRetrievalStopwatch.Stop();
                var responses = new List<AOIResponse>(mappedProducts.Count);

                mappingStopwatch.Start();
                foreach (var mappedProduct in mappedProducts)
                {
                    tracksByName.TryGetValue(mappedProduct.DatasetName, out var s101Tracks);
                    var s57Tracks = mappedProduct.S57?.datasetName is string mapped ? tracksByName.GetValueOrDefault(mapped) : null;
                    var s101Track = s101Tracks?.FirstOrDefault(track => track.ProductSpecification == ProductSpecification.S101);
                    var s57Track = s57Tracks?.FirstOrDefault(track => track.ProductSpecification == ProductSpecification.S57);
                    packages.TryGetValue(mappedProduct.DatasetName, out var activePackage);
                    responses.Add(new AOIResponse
                    {
                        Geometry = mappedProduct.Geometry,
                        Attributes = mappedProduct.S57 is { } member
                            ? CreateEncPackageAttributes(selectedLayer, mappedProduct.Product, member, s101Track, s57Track, activePackage)
                            : activePackage is not null
                                ? CreateEncPackageAttributes(selectedLayer, mappedProduct.Product, null, s101Track, null, activePackage)
                                : CreateStandaloneAttributes(mappedProduct.Product, s101Track)
                    });
                }
                mappingStopwatch.Stop();

                responseItemCount = responses.Count;
                succeeded = true;

                return Ok(responses);
            }
            finally
            {
                controllerStopwatch.Stop();

                _logger.LogTrace(
                    "AOI controller profiling completed. RequestId: {RequestId}. CorrelationId: {CorrelationId}. Success: {Success}. ControllerDurationMs: {ControllerDurationMs}. GeometryRetrievalMs: {GeometryRetrievalMs}. ProductStateRetrievalMs: {ProductStateRetrievalMs}. MappingMs: {MappingMs}. RepositoryCallCount: {RepositoryCallCount}. ProductCount: {ProductCount}. GeometryCount: {GeometryCount}. ResponseItemCount: {ResponseItemCount}. SkippedProductCount: {SkippedProductCount}. CacheState: {CacheState}",
                    requestId,
                    correlationId,
                    succeeded,
                    controllerStopwatch.Elapsed.TotalMilliseconds,
                    geometryRetrievalStopwatch.Elapsed.TotalMilliseconds,
                    productStateRetrievalStopwatch.Elapsed.TotalMilliseconds,
                    mappingStopwatch.Elapsed.TotalMilliseconds,
                    repositoryCallCount,
                    productCount,
                    geometryCount,
                    responseItemCount,
                    skippedProductCount,
                    cacheState
                );
            }
        }

        /// <summary>
        /// Gets workflow status for one S-128 product, including package status for mapped ENC products.
        /// </summary>
        /// <param name="productSpecification">Optional exact specification of the selected ENC member or bathymetric dataset.</param>
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict, "application/json")]
        [HttpGet("{name}/status", Name = "GetElectronicProductPackageStatus")]
        [ResponseCache(NoStore = true)]
        public async Task<IActionResult> GetElectronicProductPackageStatus(string name, CancellationToken cancellationToken,
            [FromServices] BathymetricSurfaceService? bathymetry = null, [FromServices] ProductActionService? actionService = null,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null)
        {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");
            var sw = Stopwatch.StartNew();
            var product = ReadProduct(name, selectedSpecification);
            if (product is null || !ProductSpecificationNames.TryParse(product.productSpecification?.name, out var actual, fromCatalogue: true) ||
                actual is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102))
                return NotFound(new ApiResponse { Success = false, Message = "No matching product exists.", DurationMs = sw.ElapsedMilliseconds });

            var permissions = actionService is null ? default : await actionService.PermissionsAsync(User);
            if (actual == ProductSpecification.S102) {
                var status = await (bathymetry ?? throw new InvalidOperationException("Bathymetric surface service is unavailable."))
                    .GetCurrentAsync(product.datasetName!, cancellationToken, permissions);
                return status is null ? NotFound() : Ok(new ApiResponse<ExternalProductExportResponse> {
                    Data = status, TotalHits = 1, DurationMs = sw.ElapsedMilliseconds
                });
            }

            var mapped = await ReadPackageAttributesAsync(product, cancellationToken);
            if (mapped is not { } pair)
                return Conflict("The selected ENC product requires an unambiguous mapping.");
            var attributes = pair.Attributes;
            if (actionService is not null)
                await PopulateActionsAsync(attributes, pair.Package, pair.S101, pair.S57, actionService, permissions, cancellationToken);
            if (pair.Package is null && attributes.Package?.S57 is null) {
                var actions = attributes.Package?.S101.AvailableActions ?? [];
                attributes = CreateStandaloneAttributes(product, pair.S101);
                attributes.AvailableActions = actions;
                attributes.ActionSnapshot = ActionSnapshot.Dataset(pair.S101?.LatestRevisionId);
            }
            return Ok(new ApiResponse<Attributes> { Data = attributes, TotalHits = 1, DurationMs = sw.ElapsedMilliseconds });
        }

        /// <summary>Applies scoped action decisions to the same track observations already used for status and detail.</summary>
        private static async Task PopulateActionsAsync(Attributes attributes, EncPackage? package, ProductExportTrackRecord? s101,
            ProductExportTrackRecord? s57, ProductActionService service, ActionPermissions permissions, CancellationToken token) {
            if (package is not null) {
                var result = await service.PackageAsync(package, s101, s57, permissions, token);
                attributes.AvailableActions = result.Actions;
                attributes.PackageControl = result.Control;
                attributes.ActionSnapshot = ActionSnapshot.Package(package.Id, s101?.LatestRevisionId, s57?.LatestRevisionId);
            }
            if (attributes.Package is not { } pair) return;
            var inPackage = package is not null;
            var primaryActions = ProductActionService.DatasetActions(ProductSpecification.S101, s101, inPackage,
                ProductActionService.PeerBlocked(s57), permissions);
            if (await service.CanRecoverSnapshotAsync(s101, s57, permissions, token)) {
                attributes.AvailableActions = [.. attributes.AvailableActions, ProductAction.Export];
                if (!inPackage) primaryActions = [.. primaryActions, ProductAction.Export];
            }
            attributes.Package = pair with {
                S101 = pair.S101 with { ActionSnapshot = ActionSnapshot.Dataset(s101?.LatestRevisionId), AvailableActions = primaryActions },
                S57 = pair.S57 is { } member ? member with { ActionSnapshot = ActionSnapshot.Dataset(s57?.LatestRevisionId), AvailableActions = ProductActionService.DatasetActions(ProductSpecification.S57, s57, inPackage,
                    ProductActionService.PeerBlocked(s101), permissions) } : null
            };
        }

        /// <summary>Gets one detail representation with each mapped product and its candidate shown once.</summary>
        /// <param name="name">The name of either mapped ENC member or a standalone product.</param>
        /// <param name="cancellationToken">Cancels candidate, package and artifact reads.</param>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        /// <param name="surfaces">Projects independent bathymetric actions and lifecycle from the same rules as status.</param>
        /// <returns>Current catalogue versions, member states and current candidate artifact links.</returns>
        [ProducesResponseType(typeof(ApiResponse<ProductResponse>), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound, "application/json")]
        [HttpGet("{name}", Name = "GetElectronicProduct")]
        [ResponseCache(NoStore = true)]
        public async Task<IActionResult> GetElectronicProduct(string name, CancellationToken cancellationToken = default,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null,
            [FromServices] ProductActionService? actionService = null, [FromServices] BathymetricSurfaceService? surfaces = null) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
                return BadRequest("Invalid productSpecification.");
            var sw = Stopwatch.StartNew();
            var electronicProduct = ReadProduct(name, selectedSpecification);
            if (string.IsNullOrWhiteSpace(electronicProduct?.datasetName))
                return NotFound(new ApiResponse { Success = false, Message = $"No electronic product with name '{name}' was found.", DurationMs = sw.ElapsedMilliseconds });

            var pair = await ReadPackageAttributesAsync(electronicProduct, cancellationToken);
            var permissions = actionService is null ? default : await actionService.PermissionsAsync(User);
            ProductResponse detail;
            if (pair is { } mapped && mapped.Attributes.Package is not null) {
                if (actionService is not null)
                    await PopulateActionsAsync(mapped.Attributes, mapped.Package, mapped.S101, mapped.S57, actionService, permissions, cancellationToken);
                var package = mapped.Attributes.Package!;
                var members = new List<ProductDetailMemberResponse>(2) {
                    await CreateDetailMemberAsync(package.S101, mapped.S101, cancellationToken)
                };
                if (package.S57 is { } s57)
                    members.Add(await CreateDetailMemberAsync(s57, mapped.S57, cancellationToken));
                detail = new ProductResponse {
                    Name = package.SourceDatasetName, Status = mapped.Attributes.Status, ErrorMessage = package.ErrorMessage,
                    UsageBand = package.UsageBand, DisplayScale = package.DisplayScale, PackageId = package.PackageId,
                    DetectedAtUtc = package.DetectedAtUtc, BuiltAtUtc = package.BuiltAtUtc, Members = members,
                    ActionSnapshot = mapped.Attributes.ActionSnapshot, AvailableActions = mapped.Attributes.AvailableActions, PackageControl = mapped.Attributes.PackageControl
                };
            }
            else {
                // Non-ENC products and ambiguous mappings must not inherit another member's version or artifacts.
                var canonicalName = electronicProduct.datasetName.Trim();
                var specification = electronicProduct.productSpecification?.name?.Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant() ?? string.Empty;
                var supported = Enum.TryParse<ProductSpecification>(specification, out var parsed) && Enum.IsDefined(parsed);
                var track = supported ? await _workflowRepository.GetTrackAsync(canonicalName, parsed, cancellationToken) : null;
                var current = supported ? null : await _repository.GetCurrentByNameAsync(canonicalName);
                var state = track?.State ?? current?.State ?? ProductState.Idle;
                var error = track is null ? PublicExportError.For(current) : PublicExportError.For(track);
                var isEnc = specification is "S101" or "S57";
                var surface = parsed == ProductSpecification.S102 && surfaces is not null
                    ? await surfaces.GetCurrentAsync(canonicalName, cancellationToken, permissions) : null;
                detail = new ProductResponse {
                    Name = canonicalName, UsageBand = electronicProduct.specificUsage, DisplayScale = electronicProduct.optimumDisplayScale,
                    Status = isEnc ? ProductStatus.Error : Enum.TryParse<ProductStatus>(surface?.Lifecycle, out var lifecycle) ? lifecycle : (ProductStatus)state,
                    ErrorMessage = isEnc ? error ?? "The ENC package mapping is unavailable." : error,
                    ActionSnapshot = ActionSnapshot.Dataset(track?.LatestRevisionId),
                    AvailableActions = surface is not null && surface.ActionSnapshot == ActionSnapshot.Dataset(track?.LatestRevisionId)
                        ? surface.AvailableActions : [],
                    Members = [new(canonicalName, ProductSpecificationNames.Format(specification), electronicProduct.editionNumber, electronicProduct.updateNumber,
                        electronicProduct.issueDate, track?.CandidateEdition, track?.CandidateUpdate, state,
                        track?.IsManuallyFrozen == true || current?.IsManuallyFrozen == true, false, error, track?.UpdatedAtUtc,
                        await ReadCurrentArtifactLinksAsync(track, false, cancellationToken)) { ActionSnapshot = ActionSnapshot.Dataset(track?.LatestRevisionId) }]
                };
            }

            return Ok(new ApiResponse<ProductResponse> { Data = detail, TotalHits = 1, DurationMs = sw.ElapsedMilliseconds });
        }

        /// <summary>Projects the existing package status without repeating either member's current or candidate version.</summary>
        /// <param name="member">The member of the same package observation.</param>
        /// <param name="track">The SQL track used to compute that member's state.</param>
        /// <param name="token">Cancels the artifact lookup.</param>
        /// <returns>One independently versioned member with current artifact links.</returns>
        private async Task<ProductDetailMemberResponse> CreateDetailMemberAsync(EncPackageProductResponse member, ProductExportTrackRecord? track, CancellationToken token) => new(
            member.DatasetName, ProductSpecificationNames.Format(member.ProductSpecification), member.CurrentEdition, member.CurrentUpdate, member.IssueDate,
            member.CandidateEdition, member.CandidateUpdate, member.Status, member.Held, member.Discarded, member.ErrorMessage,
            track?.UpdatedAtUtc, await ReadCurrentArtifactLinksAsync(track, member.Discarded, token)) {
                ActionSnapshot = member.ActionSnapshot, AvailableActions = member.AvailableActions,
                CatalogueJobState = member.CatalogueJobState, DeliveryMode = member.DeliveryMode
            };

        /// <summary>Returns only artifacts for the current candidate, never artifacts belonging to a discarded or published version.</summary>
        /// <param name="track">Current member workflow track, if any.</param>
        /// <param name="discarded">Whether the package marks the member discarded.</param>
        /// <param name="token">Cancels revision and artifact reads.</param>
        /// <returns>Download links for the current revision, or an empty list.</returns>
        private async Task<IReadOnlyList<ProductArtifactLinkResponse>> ReadCurrentArtifactLinksAsync(ProductExportTrackRecord? track, bool discarded, CancellationToken token) {
            if (discarded || track is not { CandidateEdition: not null, CandidateUpdate: not null } ||
                await _workflowRepository.GetLatestRevisionIdAsync(track.Id, token) is not Guid revisionId)
                return [];
            var artifacts = await _workflowRepository.GetValidationArtifactsAsync(revisionId, token);
            return artifacts.Select(artifact => new ProductArtifactLinkResponse(artifact.Id, artifact.FileName, artifact.MediaType, artifact.CreatedAtUtc,
                Url.RouteUrl(ArtifactController.DownloadRoute, new { id = artifact.Id }) ?? $"/artifact/{artifact.Id:D}/download")).ToArray();
        }

        /// <summary>
        /// Get a specific electronic product's AOI.
        /// </summary>
        /// <param name="name">The name of the dataset.</param>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        /// <returns>The product's AOI and authoritative product specification.</returns>
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status500InternalServerError, "application/json")]
        [HttpGet("{name}/aoi", Name = "GetElectronicProductAoi")]
        public async Task<IActionResult> GetElectronicProductAoi(string name, [FromServices] BathymetricSurfaceService? bathymetry = null,
            CancellationToken cancellationToken = default, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");

            var sw = Stopwatch.StartNew();
            ExportProductIdentity? identity;
            try {
                identity = ExportProductResolver.Resolve(_electronicProductManager, name, selectedSpecification);
            }
            catch (ProductMappingIntegrityException ex) {
                _logger.LogError(ex, "Electronic Product AOI identity resolution failed. DatasetName: {DatasetName}.", name);
                return Conflict(new ApiResponse<AOIResponse> {
                    Success = false, Message = "The electronic product identity is ambiguous or invalid.", DurationMs = sw.ElapsedMilliseconds
                });
            }

            if (identity is null || identity.ProductSpecification == ProductSpecification.S122 ||
                ExportProductResolver.ReadExact(_electronicProductManager, identity.DatasetName, identity.ProductSpecification) is not { } product)
                return NotFound(new ApiResponse<AOIResponse> { Success = false, Message = $"No electronic product with name '{name}' was found.", DurationMs = sw.ElapsedMilliseconds });

            // The S-57 member uses its mapped S-101 footprint. Each other product owns its Surface geometry.
            var footprint = identity;
            if (identity.ProductSpecification == ProductSpecification.S57) {
                if (ExportProductResolver.ResolveEncSource(_electronicProductManager, identity) is not { } source)
                    return Conflict(new ApiResponse<AOIResponse> {
                        Success = false, Message = "The S-57 product does not have a unique mapped S-101 AOI.", DurationMs = sw.ElapsedMilliseconds
                    });
                footprint = new(source, ProductSpecification.S101);
            }

            var geometry = await _electronicProductManager.GetDatasetBoundary(footprint.DatasetName, footprint.ProductSpecification.ToString(), cancellationToken);
            if (string.IsNullOrEmpty(geometry))
                return NotFound(new ApiResponse<AOIResponse> {
                    Success = false, Message = $"No Surface geometry was found for '{identity.DatasetName}'.", DurationMs = sw.ElapsedMilliseconds
                });

            var current = (await _repository.GetCurrentByNamesAsync([identity.DatasetName], identity.ProductSpecification)).SingleOrDefault();
            var attributes = new Attributes {
                DatasetName = identity.DatasetName,
                ProductSpecification = ProductSpecificationNames.Format(identity.ProductSpecification),
                Status = (ProductStatus)(current?.State ?? ProductState.Idle),
                DisplayScale = product.optimumDisplayScale,
                UsageBand = product.specificUsage,
                Edition = product.editionNumber,
                Update = product.updateNumber,
                IssueDate = product.issueDate,
                ErrorMessage = PublicExportError.For(current)
            };
            if (identity.ProductSpecification == ProductSpecification.S102 && bathymetry is not null) {
                attributes.BathymetricSurface = await bathymetry.GetCurrentAsync(identity.DatasetName, cancellationToken);
                if (Enum.TryParse<ProductStatus>(attributes.BathymetricSurface?.Lifecycle, out var lifecycle)) attributes.Status = lifecycle;
            }
            else if (identity.ProductSpecification is ProductSpecification.S101 or ProductSpecification.S57 &&
                await ReadPackageAttributesAsync(product, cancellationToken) is { } mapped && (mapped.Package is not null || mapped.S101 is not null || mapped.S57 is not null)) {
                attributes.Package = mapped.Attributes.Package;
                attributes.Status = mapped.Attributes.Status;
                attributes.ErrorMessage = mapped.Attributes.ErrorMessage;
            }

            return Ok(new ApiResponse<AOIResponse> {
                Data = new AOIResponse { Geometry = geometry, Attributes = attributes }, TotalHits = 1, DurationMs = sw.ElapsedMilliseconds
            });
        }

        /// <summary>
        /// Get operational dashboard activity for electronic products within the selected Danish time range.
        /// </summary>
        /// <param name="from">Required Danish date or date-time. A date-only value is treated as start of day in Europe/Copenhagen.</param>
        /// <param name="to">Optional Danish date or date-time. A date-only value is treated as the next day exclusive in Europe/Copenhagen.</param>
        /// <param name="productSpecification">Optional specification for the activity rows and linked reports.</param>
        /// <returns>Dashboard summary and activity rows derived from normalized product-track history.</returns>
        [ProducesResponseType(typeof(ApiResponse<DashboardResponse>), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status500InternalServerError, "application/json")]
        [HttpGet("dashboard", Name = "GetElectronicProductsDashboard")]
        public async Task<IActionResult> GetElectronicProductsDashboard(
            [FromQuery] string? from,
            [FromQuery] string? to = null,
            [FromQuery] string? search = null,
            [FromQuery] string? product = null,
            [FromQuery] string? type = null,
            [FromQuery] string? status = null,
            [FromQuery] string? importance = null,
            [FromQuery] string? reports = null,
            [FromQuery] int? pageSize = null,
            [FromQuery] string? cursor = null,
            [FromQuery] string? sortBy = null,
            [FromQuery] string? sortDirection = null,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null)
        {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
                return BadRequest("Invalid productSpecification.");
            var scope = selectedSpecification.HasValue ? ProductSpecificationNames.Format(selectedSpecification.Value) : null;
            var totalStopwatch = Stopwatch.StartNew();

            if (!TryCreateDashboardRange(
                from,
                to,
                out var fromDanishTime,
                out var toDanishTime,
                out var fromDatabaseTime,
                out var toDatabaseTime,
                out var validationMessage))
            {
                return BadRequest(new ApiResponse
                {
                    Success = false,
                    Message = validationMessage,
                    DurationMs = totalStopwatch.ElapsedMilliseconds
                });
            }

            if (!DashboardQueryOptions.TryCreate(
                search,
                product,
                type,
                status,
                importance,
                reports,
                pageSize,
                cursor,
                out var queryOptions,
                out validationMessage,
                sortBy ?? (HttpContext?.Request.Query.ContainsKey("sortBy") == true ? "" : null),
                sortDirection ?? (HttpContext?.Request.Query.ContainsKey("sortDirection") == true ? "" : null)))
            {
                return BadRequest(new ApiResponse
                {
                    Success = false,
                    Message = validationMessage,
                    DurationMs = totalStopwatch.ElapsedMilliseconds
                });
            }

            var repositoryStopwatch = Stopwatch.StartNew();
            var rows = (await _repository.GetHistoryAsync(fromDatabaseTime, toDatabaseTime)).ToArray();
            repositoryStopwatch.Stop();

            var mappingStopwatch = Stopwatch.StartNew();
            var sourceActivities = rows.Select(ToDashboardActivity)
                .Where(activity => scope is null || activity.ProductSpecification == scope).ToArray();
            mappingStopwatch.Stop();

            // Read immutable delivery decisions, current track health and file metadata independently
            // of paged history. Dashboard list filters still operate on complete linked activities.
            var reportingStopwatch = Stopwatch.StartNew();
            DashboardReportingSnapshot? reporting = null;
            if (_dashboardReportingRepository is not null)
            {
                var datasetFilter = queryOptions.Product == DashboardQueryOptions.AnyValue
                    ? null : queryOptions.Product;
                reporting = await _dashboardReportingRepository.LoadAsync(
                    fromDatabaseTime, toDatabaseTime, datasetFilter,
                    HttpContext?.RequestAborted ?? CancellationToken.None);
                if (scope is not null)
                    reporting = new DashboardReportingSnapshot(
                        reporting.Deliveries.Where(item => ProductSpecificationNames.Format(item.ProductSpecification) == scope).ToArray(),
                        reporting.Tracks.Where(item => ProductSpecificationNames.Format(item.ProductSpecification) == scope).ToArray(),
                        reporting.Artifacts.Where(item => ProductSpecificationNames.Format(item.ProductSpecification) == scope).ToArray());
            }
            reportingStopwatch.Stop();

            var filteringStopwatch = Stopwatch.StartNew();
            var availability = reporting is null ? null
                : DashboardReportingProjector.CreateReportAvailability(reporting.Artifacts);
            var queryResult = DashboardQueryProcessor.Execute(sourceActivities, queryOptions, availability);
            filteringStopwatch.Stop();

            var responseData = DashboardQueryProcessor.CreateResponse(
                fromDanishTime,
                toDanishTime,
                GetDashboardNow(),
                queryResult,
                DashboardTimeZoneId);
            if (reporting is not null)
                DashboardReportingProjector.Apply(responseData, reporting, queryOptions,
                    queryResult.FilteredActivities,
                    artifact => Url?.RouteUrl(ArtifactController.DownloadRoute, new { id = artifact.Id }) ?? $"/artifact/{artifact.Id:D}/download");

            var response = new ApiResponse<DashboardResponse>
            {
                Data = responseData,
                TotalHits = queryResult.FilteredActivities.Count,
                DurationMs = totalStopwatch.ElapsedMilliseconds
            };

            _logger.LogInformation(
                "Dashboard query completed. SourceRows: {SourceRows}. FilteredRows: {FilteredRows}. ReturnedRows: {ReturnedRows}. RepositoryMs: {RepositoryMs}. MappingMs: {MappingMs}. ReportingMs: {ReportingMs}. FilteringAndPagingMs: {FilteringAndPagingMs}. TotalMs: {TotalMs}.",
                rows.Length,
                queryResult.FilteredActivities.Count,
                queryResult.PageActivities.Count,
                repositoryStopwatch.Elapsed.TotalMilliseconds,
                mappingStopwatch.Elapsed.TotalMilliseconds,
                reportingStopwatch.Elapsed.TotalMilliseconds,
                filteringStopwatch.Elapsed.TotalMilliseconds,
                totalStopwatch.Elapsed.TotalMilliseconds);

            return Ok(response);
        }

        /// <summary>
        /// Get the history of a specific electronic product.
        /// </summary>
        /// <param name="name">The name of the dataset.</param>
        /// <param name="includeIcEncDeliveries">Whether to include IC-ENC delivery history for the configured workflow.</param>
        /// <param name="specification">Exact electronic Product specification required when delivery history is requested.</param>
        /// <param name="cancellationToken">Cancellation for the optional delivery history read.</param>
        /// <param name="productSpecification">Optional exact specification for the state history and audit events.</param>
        /// <returns>The product.</returns>
        [ProducesResponseType(typeof(ProductHistoryEnvelope), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status500InternalServerError, "application/json")]
        [HttpGet("{name}/history", Name = "GetElectronicProductHistory")]
        public async Task<IActionResult> GetElectronicProductHistory(string name,
            [FromQuery] string? includeIcEncDeliveries = null,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101)] string? specification = null,
            CancellationToken cancellationToken = default, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null)
        {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
                return BadRequest("Invalid productSpecification.");
            var sw = Stopwatch.StartNew();
            var response = new ProductHistoryEnvelope();
            var includeDeliveries = false;
            var query = HttpContext?.Request.Query;
            if ((query?.TryGetValue(nameof(includeIcEncDeliveries), out var rawOptIn) == true && rawOptIn.Count != 1)
                || ((includeIcEncDeliveries is not null || query?.ContainsKey(nameof(includeIcEncDeliveries)) == true)
                    && !bool.TryParse(includeIcEncDeliveries, out includeDeliveries)))
                return BadRequest(new ApiResponse { Success = false, Message = "Invalid IC-ENC History option." });

            if (includeDeliveries && query?.ContainsKey(nameof(specification)) != true)
                specification ??= selectedSpecification?.ToString();
            if (includeDeliveries) {
                if (!ProductSpecificationNames.TryParse(specification, out var deliverySpecification) ||
                    deliverySpecification is not (ProductSpecification.S57 or ProductSpecification.S101) ||
                    selectedSpecification.HasValue && selectedSpecification != deliverySpecification ||
                    (query?.TryGetValue(nameof(specification), out var rawSpecification) == true && rawSpecification.Count != 1))
                    return BadRequest(new ApiResponse { Success = false, Message = "IC-ENC History requires S-57 or S-101." });
                specification = deliverySpecification.Value.ToString();
            }

            if (includeDeliveries) cancellationToken.ThrowIfCancellationRequested();
            var electronicProduct = ReadProduct(name, selectedSpecification);

            if (electronicProduct == null)
            {
                response.Success = false;
                response.Message = $"No electronic product with name '{name}' was found.";
                response.DurationMs = sw.ElapsedMilliseconds;
                return NotFound(response);
            }

            var rows = await _repository.GetHistoryByNameAsync(name);
            var historyRows = rows.Where(row => selectedSpecification is null ||
                ProductSpecificationNames.TryParse(row.ProductSpecification, out var actual, fromCatalogue: true) &&
                actual == selectedSpecification).ToArray();

            response.Data = [
                .. historyRows.Select(r => new ProductHistoryResponse
                {
                    Id = r.Id,
                    Name = r.Name,
                    ProductSpecification = ProductSpecificationNames.Format(r.ProductSpecification),
                    Edition = r.EditionNo,
                    Update = r.UpdateNo,
                    Status = Enum.Parse<ProductStatus>(r.State.ToString()),
                    From = r.Date_From,
                    To = r.Date_to,
                    Owner = TrimUsername(r.Owner),
                    ErrorCode = r.ErrorCode,
                    ErrorMessage = PublicExportError.For(r),
                    IsManuallyFrozen = r.IsManuallyFrozen
                })
            ];
            response.TotalHits = historyRows.Length;
            string? canonicalDatasetName;
            try { canonicalDatasetName = ProductHistoryEventContract.NormalizeDatasetName(name); }
            catch (ArgumentException)
            {
                // Audit storage limits must not reject a Product already resolved by the state-history flow.
                // Such a name cannot have audit events written through the audit contract.
                canonicalDatasetName = null;
            }
            if (canonicalDatasetName != null)
            {
                if (historyEventService is null)
                    throw new InvalidOperationException("Product History audit service is not configured.");
                var events = await historyEventService.GetFinalizedByDatasetNameAsync(canonicalDatasetName);
                var historyIds = historyRows.Select(row => row.Id).ToHashSet();
                response.Events = events.Where(e => e.FinalizedAtUtc.HasValue && (selectedSpecification is null ||
                    (e.StateRecordId is Guid stateId ? historyIds.Contains(stateId) : MatchesAuditSpecification(e.ExportTarget, selectedSpecification.Value))))
                    .Select(ProductHistoryEventResponse.FromRecord).ToArray();
                response.EventTotalHits = response.Events.Length;
            }
            if (includeDeliveries)
                response.IcEncDeliveries = await ReadIcEncDeliveryHistoryAsync(name,
                    electronicProduct.datasetName ?? name, specification!, cancellationToken);

            response.DurationMs = sw.ElapsedMilliseconds;

            return this.Ok(response);
        }

        private async Task<ProductIcEncDeliveryHistoryResponse> ReadIcEncDeliveryHistoryAsync(
            string requestedName, string resolvedName, string specification, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var exactProduct = _electronicProductManager.ElectronicProduct(requestedName, specification);
                var owner = exactProduct?.datasetName?.Trim();
                if (deliveryHistoryRepository is not null && owner is { Length: > 0 and <= 64 }
                    && string.Equals(owner, requestedName.Trim(), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(exactProduct?.productSpecification?.name?.Replace("-", string.Empty).Trim().ToUpperInvariant(),
                        specification, StringComparison.Ordinal))
                {
                    var history = await deliveryHistoryRepository.GetAsync(owner, specification, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    return history with { ProductSpecification = ProductSpecificationNames.Format(history.ProductSpecification) };
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogWarning("IC-ENC delivery History could not be loaded ({FailureType}).", error.GetType().Name);
            }
            return ProductIcEncDeliveryHistoryResponse.Unavailable(resolvedName, ProductSpecificationNames.Format(specification));
        }

        private static DashboardActivityResponse ToDashboardActivity(ProductRecord record)
        {
            var metadata = GetDashboardActivityMetadata(record.State);
            var hasDatasetName = !string.IsNullOrWhiteSpace(record.Name);

            return new DashboardActivityResponse
            {
                Id = CreateDashboardActivityId(record),
                Timestamp = ConvertDatabaseTimeToDashboardTime(record.Date_From),
                DatasetName = record.Name,
                ProductName = record.Name,
                ProductSpecification = ProductSpecificationNames.Format(record.ProductSpecification),
                Type = metadata.Type,
                Severity = metadata.Severity,
                Title = metadata.Title,
                Description = string.IsNullOrWhiteSpace(PublicExportError.For(record)) ? metadata.Description : PublicExportError.For(record),
                Status = metadata.Status,
                Actor = TrimUsername(record.Owner),
                Edition = record.EditionNo,
                Update = record.UpdateNo,
                Links = new DashboardActivityLinksResponse
                {
                    Review = hasDatasetName,
                    Analyze = hasDatasetName,
                    History = hasDatasetName,
                    IcEncReports = [],
                    InternalValidationReports = []
                },
                Details = CreateDashboardActivityDetails(record)
            };
        }

        private static List<DashboardActivityDetailResponse> CreateDashboardActivityDetails(ProductRecord record)
        {
            var details = new List<DashboardActivityDetailResponse>
            {
                new() { Label = "Product specification", Value = record.ProductSpecification },
                new() { Label = "Source state", Value = record.State.ToString() },
                new() { Label = "Edition", Value = record.EditionNo.ToString(CultureInfo.InvariantCulture) },
                new() { Label = "Update", Value = record.UpdateNo.ToString(CultureInfo.InvariantCulture) }
            };

            var owner = TrimUsername(record.Owner);

            if (!string.IsNullOrWhiteSpace(owner))
            {
                details.Add(new DashboardActivityDetailResponse { Label = "Owner", Value = owner });
            }

            if (!string.IsNullOrWhiteSpace(record.ErrorCode))
                details.Add(new DashboardActivityDetailResponse { Label = "Error code", Value = record.ErrorCode });

            if (!string.IsNullOrWhiteSpace(PublicExportError.For(record)))
                details.Add(new DashboardActivityDetailResponse { Label = "Error message", Value = PublicExportError.For(record) });

            return details;
        }

        private async Task<(Attributes Attributes, ProductExportTrackRecord? S101, ProductExportTrackRecord? S57, EncPackage? Package)?> ReadPackageAttributesAsync(ElectronicProduct requestedProduct, CancellationToken cancellationToken) {
            var source = requestedProduct;
            if (!MatchesProductSpecification(source, ProductSpecification.S101)) {
                if (!MatchesProductSpecification(source, ProductSpecification.S57) || string.IsNullOrWhiteSpace(source.datasetName)) return null;
                var sources = _electronicProductManager.GetMappedElectronicProducts(source.datasetName, ProductSpecification.S101.ToString());
                if (sources.Count != 1) return null;
                source = sources[0];
            }
            if (!MatchesProductSpecification(source, ProductSpecification.S101) || string.IsNullOrWhiteSpace(source.datasetName)) return null;
            var sourceName = source.datasetName.Trim();
            var mapped = _electronicProductManager.GetMappedElectronicProducts(sourceName, ProductSpecification.S57.ToString());
            if (mapped.Count > 1 || mapped.Count == 1 && (!MatchesProductSpecification(mapped[0], ProductSpecification.S57) ||
                string.IsNullOrWhiteSpace(mapped[0].datasetName))) return null;
            var s57 = mapped.SingleOrDefault();
            if (MatchesProductSpecification(requestedProduct, ProductSpecification.S57) &&
                !string.Equals(s57?.datasetName?.Trim(), requestedProduct.datasetName?.Trim(), StringComparison.OrdinalIgnoreCase))
                return null;
            var tracks = await _workflowRepository.GetTracksByNamesAsync(s57 is null ? [sourceName] : [sourceName, s57.datasetName!], cancellationToken);
            var s101Track = tracks.FirstOrDefault(track => track.ProductSpecification == ProductSpecification.S101 && string.Equals(track.DatasetName, sourceName, StringComparison.OrdinalIgnoreCase));
            var s57Track = tracks.FirstOrDefault(track => track.ProductSpecification == ProductSpecification.S57 && string.Equals(track.DatasetName, s57?.datasetName, StringComparison.OrdinalIgnoreCase));
            var active = _packageRepository is null ? null : (await _packageRepository.GetActiveAsync([sourceName], cancellationToken, includeSourceYaml: false)).GetValueOrDefault(sourceName);
            return (CreateEncPackageAttributes(PackageLayer.ENC, source, s57, s101Track, s57Track, active), s101Track, s57Track, active);
        }

        private ElectronicProduct? ResolveMappedS57(string sourceName) {
            var mapped = _electronicProductManager.GetMappedElectronicProducts(sourceName, ProductSpecification.S57.ToString());
            return mapped is [var member] && MatchesProductSpecification(member, ProductSpecification.S57) &&
                !string.IsNullOrWhiteSpace(member.datasetName) &&
                !string.Equals(sourceName.Trim(), member.datasetName.Trim(), StringComparison.OrdinalIgnoreCase) ? member : null;
        }

        private static Attributes CreateStandaloneAttributes(ElectronicProduct product, ProductExportTrackRecord? track) => new() {
            DatasetName = product.datasetName,
            ProductSpecification = ProductSpecificationNames.S101,
            DisplayScale = product.optimumDisplayScale,
            UsageBand = product.specificUsage,
            Edition = product.editionNumber,
            Update = product.updateNumber,
            IssueDate = product.issueDate,
            Status = track switch {
                { IsManuallyFrozen: true } => ProductStatus.Frozen,
                { State: ProductState.Idle, HasActiveWork: true } => ProductStatus.Exporting,
                _ => (ProductStatus)(track?.State ?? ProductState.Idle)
            },
            ErrorMessage = PublicExportError.For(track)
        };

        /// <summary>Shared status projection for complete AOI loads and single-product status reads.</summary>
        private static Attributes CreateEncPackageAttributes(
            PackageLayer layer, ElectronicProduct product, ElectronicProduct? s57,
            ProductExportTrackRecord? s101Track,
            ProductExportTrackRecord? s57Track, EncPackage? activePackage)
        {
            var status = EncPackageStatusResolver.Resolve(activePackage, s57Track, s101Track);
            var packageError = status == EncPackageStatus.Error
                ? EncPackageStatusResolver.GetErrorMessage(activePackage, s57Track, s101Track)
                : null;
            var package = new EncPackageResponse(layer, product.datasetName!.Trim(), product.specificUsage,
                product.optimumDisplayScale, activePackage?.DetectedAtUtc, status, packageError,
                s57 is null ? null : CreatePackageProduct(s57, ProductSpecification.S57, s57Track, activePackage?.S57Discarded == true),
                CreatePackageProduct(product, ProductSpecification.S101, s101Track, activePackage?.S101Discarded == true))
            {
                PackageId = activePackage?.Id,
                HasActivePackage = activePackage is not null,
                Paused = activePackage?.IsPaused == true,
                BuiltAtUtc = activePackage?.BuiltAtUtc
            };
            return new Attributes
            {
                DatasetName = product.datasetName,
                Package = package,
                Status = status switch
                {
                    EncPackageStatus.Exporting => ProductStatus.Exporting,
                    EncPackageStatus.Validating => ProductStatus.Validating,
                    EncPackageStatus.Exported => ProductStatus.Exported,
                    EncPackageStatus.AcceptedForDistribution => ProductStatus.AcceptedForDistribution,
                    EncPackageStatus.Error => ProductStatus.Error,
                    EncPackageStatus.InTransit => ProductStatus.InTransit,
                    EncPackageStatus.Ready => ProductStatus.ReadyForDistribution,
                    EncPackageStatus.Hold => ProductStatus.Frozen,
                    EncPackageStatus.ChangesDetected => ProductStatus.ChangesDetected,
                    _ => ProductStatus.Idle
                },
                DisplayScale = product.optimumDisplayScale,
                UsageBand = product.specificUsage,
                ErrorMessage = packageError
            };
        }

        /// <summary>Separates the published catalogue version from the SQL candidate version in a package response.</summary>
        private static EncPackageProductResponse CreatePackageProduct(ElectronicProduct product, ProductSpecification specification, ProductExportTrackRecord? track, bool discarded) => new(
            product.datasetName?.Trim() ?? string.Empty,
            specification,
            product.editionNumber ?? track?.PublishedEdition ?? 0,
            product.updateNumber ?? track?.PublishedUpdate ?? 0,
            product.issueDate,
            discarded ? null : track?.CandidateEdition,
            discarded ? null : track?.CandidateUpdate,
            track?.State ?? ProductState.Idle,
            track?.IsManuallyFrozen == true,
            discarded,
            discarded ? null : PublicExportError.For(track)) {
                CatalogueJobState = track?.CatalogueJobState, DeliveryMode = track?.ConfirmedDeliveryMode
            };

        private static string[] NormalizeWorkspaceDatasetNames(IEnumerable<string>? datasetNames) =>
            (datasetNames ?? Array.Empty<string>())
                .Select(name => name?.Trim() ?? string.Empty)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        private static string CreateWorkspaceFreshnessRevision(
            ElectronicProduct electronicProduct,
            string canonicalDatasetName,
            IReadOnlyCollection<string> relatedDatasetNames,
            ProductWorkspaceFreshnessStoreSnapshot persistedSnapshot)
        {
            var relatedNameSet = relatedDatasetNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
            ProductSpecificationNames.TryParse(electronicProduct.productSpecification?.name, out var sourceSpec, fromCatalogue: true);
            var tracks = persistedSnapshot.Tracks
                .Where(track => relatedNameSet.Contains(track.DatasetName) && (sourceSpec switch {
                    ProductSpecification.S102 => track.ProductSpecification == "S102",
                    ProductSpecification.S101 or ProductSpecification.S57 => track.ProductSpecification is "S101" or "S57",
                    _ => true
                }))
                .OrderBy(track => track.DatasetName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(track => track.ProductSpecification, StringComparer.Ordinal)
                .ThenBy(track => track.TrackId)
                .Select(track => new
                {
                    track.TrackId,
                    track.DatasetName,
                    track.ProductSpecification,
                    track.State,
                    track.PublishedEdition,
                    track.PublishedUpdate,
                    track.CandidateEdition,
                    track.CandidateUpdate,
                    track.UpdatedAtUtc,
                    RowVersion = Convert.ToHexString(track.RowVersion),
                    track.StateHistoryCount,
                    track.LatestStateHistoryId,
                    track.LatestStateHistoryAtUtc,
                    track.ValidationArtifactCount,
                    track.LatestValidationArtifactId,
                    track.LatestValidationArtifactAtUtc
                })
                .ToArray();

            var canonicalAuditDatasetName = canonicalDatasetName.ToUpperInvariant();
            var audit = persistedSnapshot.AuditEvents.FirstOrDefault(item =>
                string.Equals(item.DatasetName, canonicalAuditDatasetName, StringComparison.Ordinal));

            var payload = JsonSerializer.Serialize(new
            {
                Version = 1,
                Product = new
                {
                    DatasetName = canonicalDatasetName,
                    ProductSpecification = electronicProduct.productSpecification?.name,
                    electronicProduct.editionNumber,
                    electronicProduct.updateNumber,
                    electronicProduct.issueDate,
                    electronicProduct.specificUsage,
                    electronicProduct.optimumDisplayScale
                },
                RelatedDatasetNames = relatedDatasetNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
                Tracks = tracks,
                Audit = audit is null
                    ? null
                    : new
                    {
                        audit.DatasetName,
                        audit.EventCount,
                        audit.LatestUpdatedAtUtc
                    }
            });

            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return $"v1:{Convert.ToHexString(digest).ToLowerInvariant()}";
        }

        private sealed record WorkspaceFreshnessProduct(string RequestedDatasetName, ElectronicProduct? Product);

        /// <summary>Reads an exact catalogue identity when the caller supplied a specification.</summary>
        private ElectronicProduct? ReadProduct(string name, ProductSpecification? specification) => specification is ProductSpecification selected
            ? ExportProductResolver.ReadExact(_electronicProductManager, name, selected)
            : _electronicProductManager.ElectronicProduct(name);

        /// <summary>Matches audit events that identify a track directly instead of linking a state history row.</summary>
        private static bool MatchesAuditSpecification(string? exportTarget, ProductSpecification specification) =>
            specification == ProductSpecification.S101 && string.Equals(exportTarget, "S100", StringComparison.OrdinalIgnoreCase) ||
            ProductSpecificationNames.TryParse(exportTarget, out var actual) && actual == specification;

        private static bool MatchesProductSpecification(ElectronicProduct product, ProductSpecification productSpecification)
        {
            var value = product.productSpecification?.name;
            return ProductSpecificationNames.TryParse(value, out var parsed, fromCatalogue: true) && parsed == productSpecification;
        }

        private static DashboardActivityMetadata GetDashboardActivityMetadata(ProductState state)
        {
            return state switch
            {
                ProductState.Exported => new DashboardActivityMetadata(
                    Type: "export",
                    Severity: "normal",
                    Status: "completed",
                    Title: "Export completed",
                    Description: "The product export was completed."),

                ProductState.Frozen => new DashboardActivityMetadata(
                    Type: "freeze",
                    Severity: "important",
                    Status: "active",
                    Title: "Product frozen",
                    Description: "The product is frozen and awaits manual handling."),

                ProductState.InTransit => new DashboardActivityMetadata(
                    Type: "send",
                    Severity: "normal",
                    Status: "active",
                    Title: "Sent to IC-ENC",
                    Description: "The product has been sent and is awaiting IC-ENC follow-up."),

                ProductState.Rejected => new DashboardActivityMetadata(
                    Type: "validation",
                    Severity: "critical",
                    Status: "failed",
                    Title: "Validation failed",
                    Description: "The product was rejected by IC-ENC and needs follow-up."),

                ProductState.ChangesDetected => new DashboardActivityMetadata(
                    Type: "change",
                    Severity: "normal",
                    Status: "active",
                    Title: "Changes detected",
                    Description: "Source changes are accumulating in the daily YAML summary."),

                ProductState.Exporting => new DashboardActivityMetadata(
                    Type: "export",
                    Severity: "normal",
                    Status: "active",
                    Title: "Export running",
                    Description: "An unverified candidate export is being generated."),

                ProductState.Validating => new DashboardActivityMetadata(
                    Type: "validation",
                    Severity: "normal",
                    Status: "active",
                    Title: "Validation running",
                    Description: "The generated candidate is being validated."),

                ProductState.ReadyForDistribution => new DashboardActivityMetadata(
                    Type: "export",
                    Severity: "normal",
                    Status: "completed",
                    Title: "Ready for distribution",
                    Description: "The candidate is validated but has not been accepted or published to S-128."),

                ProductState.AcceptedForDistribution => new DashboardActivityMetadata(
                    Type: "send",
                    Severity: "normal",
                    Status: "completed",
                    Title: "Accepted for distribution",
                    Description: "IC-ENC acceptance is recorded; S-128 publication can be performed by a future workflow."),

                ProductState.Published => new DashboardActivityMetadata(
                    Type: "publication",
                    Severity: "normal",
                    Status: "completed",
                    Title: "Published",
                    Description: "The accepted version is recorded as publicly available."),

                ProductState.Cancelled => new DashboardActivityMetadata(
                    Type: "cancel",
                    Severity: "normal",
                    Status: "completed",
                    Title: "Export cancelled",
                    Description: "The unverified candidate export was cancelled."),

                ProductState.Error => new DashboardActivityMetadata(
                    Type: "error",
                    Severity: "critical",
                    Status: "failed",
                    Title: "Export error",
                    Description: "Export or validation failed and requires review."),

                ProductState.Idle => new DashboardActivityMetadata(
                    Type: "lifecycle",
                    Severity: "normal",
                    Status: "idle",
                    Title: "Product idle",
                    Description: "The product has no active operation state."),

                _ => new DashboardActivityMetadata(
                    Type: "activity",
                    Severity: "normal",
                    Status: "completed",
                    Title: "Product activity recorded",
                    Description: "A product state change was recorded.")
            };
        }

        private static string CreateDashboardActivityId(ProductRecord record)
        {
            if (record.Id != Guid.Empty)
            {
                return record.Id.ToString("N");
            }

            return string.Join(
                    "-",
                    "dashboard",
                    record.Name,
                    TreatDatabaseTimeAsUtc(record.Date_From).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
                    record.State)
                .Replace(" ", "-", StringComparison.Ordinal);
        }

        private static string? TrimUsername(string? username) => username?.ToUpper().Replace("PROD\\", "");

        private sealed record DashboardActivityMetadata(
            string Type,
            string Severity,
            string Status,
            string Title,
            string Description);
        /// <summary>Discards the current ENC package or standalone dataset candidate, or acknowledges exact rejected deliveries.</summary>
        /// <param name="name">Name of the dataset.</param>
        /// <param name="discard">Applies the candidate's transactional discard guards.</param>
        /// <param name="clock">Provides UTC acknowledgement timestamps.</param>
        /// <param name="request">Exact rejected delivery evidence when acknowledging a rejection; otherwise omit the body.</param>
        /// <param name="token">Cancels the discard before it commits.</param>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        /// <param name="snapshot">X-Action-Snapshot from the observed candidate. Rejection acknowledgement uses exact delivery IDs instead.</param>
        /// <returns>HTTP 204 for a discarded candidate, or HTTP 409 when it is protected.</returns>
        [Authorize("productmanager:manage")]
        [HttpPut("{name}/discard")]
        public async Task<IActionResult> Discard(string name, [FromServices] CandidateDiscard discard, [FromServices] TimeProvider clock, CancellationToken token,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ProductDiscardRequest? request = null, [FromHeader(Name = ActionSnapshot.Header)] string? snapshot = null) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");
            if (selectedSpecification == ProductSpecification.S101 && !ScheduledEncWorkflow.ValidName(name))
                return BadRequest("Provide the canonical S-101 package name.");
            // Existing ENC package controls remain available during a catalogue outage.
            var product = selectedSpecification == ProductSpecification.S101 ? new ExportProductIdentity(name, ProductSpecification.S101)
                : ExportProductResolver.Resolve(_electronicProductManager, name, selectedSpecification);
            if (product is null)
                return NotFound();
            var actor = User.Identity?.Name ?? "Authenticated operator";
            if (product.ProductSpecification == ProductSpecification.S101) {
                if (!ScheduledEncWorkflow.ValidName(product.DatasetName))
                    return BadRequest("Provide the canonical S-101 package name.");
                if (_packageRepository is null)
                    return Conflict("The selected package is unavailable.");
                if (request?.RejectedDeliveryIds is { } rejected) {
                    if (rejected.Length is < 1 or > 2 || rejected.Any(id => id == Guid.Empty) || rejected.Distinct().Count() != rejected.Length)
                        return BadRequest("Provide the exact rejected delivery IDs.");
                    var result = await _packageRepository.TryAcknowledgeFailureAsync(product.DatasetName, rejected, actor, clock.GetUtcNow().UtcDateTime, token);
                    return result.Status is EncPackageFailureAcknowledgementStatus.Acknowledged or EncPackageFailureAcknowledgementStatus.AlreadyAcknowledged
                        ? NoContent() : Conflict("The selected rejection cannot be retired.");
                }
                var package = await _packageRepository.GetCurrentForDatasetAsync(product.DatasetName, ProductSpecification.S101, token);
                if (package is not null)
                    return await discard.DiscardPackageAsync(package.Id, actor, token, snapshot ?? "")
                        ? NoContent() : Conflict("The selected package cannot be discarded.");
                // Retain standalone ENC discard behavior only for an exact catalogue product.
                if (selectedSpecification == ProductSpecification.S101) {
                    product = ExportProductResolver.Resolve(_electronicProductManager, name, selectedSpecification);
                    if (product is null) return NotFound();
                }
            }
            if (request?.RejectedDeliveryIds is not null)
                return BadRequest("Rejection acknowledgement requires the canonical S-101 package name.");
            string? peerName = null;
            if (product.ProductSpecification is ProductSpecification.S101 or ProductSpecification.S57) {
                var peerSpec = product.ProductSpecification == ProductSpecification.S101 ? ProductSpecification.S57 : ProductSpecification.S101;
                var peers = _electronicProductManager.GetMappedElectronicProducts(product.DatasetName, peerSpec.ToString());
                if (peers.Count > 1 || peers.Count == 1 && (!MatchesProductSpecification(peers[0], peerSpec) || string.IsNullOrWhiteSpace(peers[0].datasetName)))
                    return Conflict("The selected dataset has no unambiguous mapping.");
                peerName = peers.SingleOrDefault()?.datasetName?.Trim();
            }
            return await discard.DiscardMemberAsync(product.DatasetName, product.ProductSpecification, actor, token, snapshot ?? "", peerName)
                ? NoContent() : Conflict("There is no eligible standalone candidate.");
        }

        /// <summary>Places the current ENC package or standalone S-102 dataset on hold.</summary>
        /// <param name="name">Name of the dataset that owns the hold.</param>
        /// <param name="locks">Coordinates mutations to the same track.</param>
        /// <param name="controls">Applies the transactional ENC package hold.</param>
        /// <param name="token">Cancels the hold request.</param>
        /// <param name="productSpecification">S-101 for the canonical ENC package, or S-102 for a standalone dataset.</param>
        /// <returns>HTTP 204 when held, or HTTP 409 when a hold is blocked.</returns>
        [Authorize("productmanager:manage")]
        [HttpPut("{name}/hold")]
        public Task<IActionResult> Hold(string name, [FromServices] IDatasetLockService locks, [FromServices] EncPackageControls controls, CancellationToken token,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) =>
            SetHoldAsync(name, true, locks, controls, productSpecification, token);

        /// <summary>Releases the current ENC package or standalone S-102 dataset hold.</summary>
        /// <param name="name">Name of the dataset that owns the hold.</param>
        /// <param name="locks">Coordinates mutations to the same track.</param>
        /// <param name="controls">Applies the transactional ENC package hold.</param>
        /// <param name="token">Cancels the release request.</param>
        /// <param name="productSpecification">S-101 for the canonical ENC package, or S-102 for a standalone dataset.</param>
        /// <returns>HTTP 204 when released, or HTTP 409 when a lease still protects the track.</returns>
        [Authorize("productmanager:manage")]
        [HttpDelete("{name}/hold")]
        public Task<IActionResult> Release(string name, [FromServices] IDatasetLockService locks, [FromServices] EncPackageControls controls, CancellationToken token,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) =>
            SetHoldAsync(name, false, locks, controls, productSpecification, token);

        /// <summary>Resolves the canonical target and applies the appropriate transactional hold guards.</summary>
        /// <param name="name">Canonical package or dataset name.</param>
        /// <param name="enabled">Whether to apply or release the hold.</param>
        /// <param name="locks">Coordinates standalone track mutations.</param>
        /// <param name="controls">Applies the ENC control transaction.</param>
        /// <param name="productSpecification">Optional exact specification to disambiguate names.</param>
        /// <param name="token">Cancels the operation.</param>
        /// <returns>HTTP 204 on success, or a conflict for protected work.</returns>
        private async Task<IActionResult> SetHoldAsync(string name, bool enabled, IDatasetLockService locks, EncPackageControls controls, string? productSpecification, CancellationToken token) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) ||
                selectedSpecification is not (null or ProductSpecification.S101 or ProductSpecification.S102))
                return BadRequest("Use the canonical S-101 package name or an S-102 dataset name.");
            if (selectedSpecification == ProductSpecification.S101 && !ScheduledEncWorkflow.ValidName(name))
                return BadRequest("Provide the canonical S-101 package name.");
            var catalogue = _electronicProductManager;
            var product = selectedSpecification == ProductSpecification.S101 ? new ExportProductIdentity(name, ProductSpecification.S101)
                : ExportProductResolver.Resolve(catalogue, name, selectedSpecification);
            if (product is null)
                return NotFound();
            if (product.ProductSpecification == ProductSpecification.S101) {
                if (!ScheduledEncWorkflow.ValidName(product.DatasetName))
                    return BadRequest("Provide the canonical S-101 package name.");
                var package = _packageRepository is null ? null : await _packageRepository.GetCurrentForDatasetAsync(product.DatasetName, ProductSpecification.S101, token);
                if (package is null)
                    return Conflict("The selected package is unavailable.");
                return await controls.SetPausedAsync(package.SourceDatasetName, package.Id, package.ControlVersion, enabled, token) is not null
                    ? NoContent() : Conflict("The selected package changed or can no longer be held or released.");
            }
            if (product.ProductSpecification != ProductSpecification.S102)
                return BadRequest("Use the canonical S-101 package name or an S-102 dataset name.");
            await using var gate = await locks.TryAcquireAsync(ProductTrackLockKey.For(product.DatasetName, product.ProductSpecification), token);
            if (gate is null)
                return Conflict("The selected product is busy.");
            var track = await _workflowRepository.GetTrackAsync(product.DatasetName, product.ProductSpecification, token);
            if (!enabled) {
                if (track is { IsManuallyFrozen: true } && (track.HasActiveWork || track.HasLiveExecutionLease)) return Conflict("Work is still active for this dataset.");
                if (track is { IsManuallyFrozen: true } &&
                    !await _workflowRepository.ClearManualFreezeAsync(track.Id, User.Identity?.Name, TimeProvider.System.GetUtcNow().UtcDateTime, token))
                    return Conflict("The previous execution lease must expire before this hold can be released.");
                return NoContent();
            }
            if (track is null) {
                var version = await catalogue.ReadFreshElectronicProductVersionAsync(product.DatasetName, product.ProductSpecification.ToString(), token);
                if (version?.Edition is not int edition || !BathymetricSurfaceService.HasPublishedVersion(edition, version.Update))
                    return Conflict("No current S-102 published version is available.");
                track = await _workflowRepository.GetOrCreateTrackAsync(product.DatasetName, product.ProductSpecification, ExportEngineKind.Hdf5, edition, 0, token);
            }
            if (track.IsManuallyFrozen)
                return NoContent();
            if (!ProductActionService.CanHold(track) || !await _workflowRepository.SetManualFreezeAsync(track.Id, User.Identity?.Name, TimeProvider.System.GetUtcNow().UtcDateTime, token))
                return Conflict("The product state prevents a hold.");
            return NoContent();
        }
    }
    /// <summary>Exact distributor rejection evidence for the current ENC package.</summary>
    /// <param name="RejectedDeliveryIds">The rejected deliveries observed by the operator; omit for ordinary discard.</param>
    public sealed record ProductDiscardRequest(Guid[]? RejectedDeliveryIds = null);
}
