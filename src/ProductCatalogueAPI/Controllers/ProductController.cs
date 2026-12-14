using ProductCatalogueAPI.Services.Operations;
using ProductCatalogueAPI.Services.Locking;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
using ProductCatalogueAPI.Services.Detection;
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
                .SelectMany(item => GetRelatedDatasetNames(item.Product!))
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
                var relatedDatasetNames = GetRelatedDatasetNames(item.Product);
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
            [FromServices] BathymetricSurfaceService? bathymetry = null, [FromServices] EncPackageControls? controls = null,
            [FromServices] IAuthorizationService? authorization = null, [FromServices] IOptionsMonitor<SendToIcEncOptions>? distribution = null,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null)
        {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");
            var sw = Stopwatch.StartNew();
            var product = ReadProduct(name, selectedSpecification);
            if (product is null || !ProductSpecificationNames.TryParse(product.productSpecification?.name, out var actual, fromCatalogue: true) ||
                actual is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102))
                return NotFound(new ApiResponse { Success = false, Message = "No matching product exists.", DurationMs = sw.ElapsedMilliseconds });

            if (actual == ProductSpecification.S102) {
                var status = await (bathymetry ?? throw new InvalidOperationException("Bathymetric surface service is unavailable."))
                    .GetCurrentAsync(product.datasetName!, cancellationToken);
                return status is null ? NotFound() : Ok(new ApiResponse<ExternalProductExportResponse> {
                    Data = status, TotalHits = 1, DurationMs = sw.ElapsedMilliseconds
                });
            }

            var mapped = await ReadPackageAttributesAsync(product, cancellationToken);
            if (mapped is not { } pair)
                return Conflict("The selected ENC product requires an unambiguous mapping.");
            var attributes = pair.Attributes;
            if (pair.Package is not null && controls is not null && authorization is not null)
                attributes.Actions = await ReadPackageActionsAsync(pair.Package, pair.S101, pair.S57, controls, authorization,
                    distribution?.CurrentValue.Mode, cancellationToken);
            if (pair.Package is null && attributes.Package?.S57 is null)
                attributes = CreateStandaloneAttributes(product, pair.S101);
            return Ok(new ApiResponse<Attributes> { Data = attributes, TotalHits = 1, DurationMs = sw.ElapsedMilliseconds });
        }

        /// <summary>Projects only actions allowed by the same pair state and policies used at mutation time.</summary>
        private async Task<EncPackageActionsResponse> ReadPackageActionsAsync(EncPackage package, ProductExportTrackRecord? s101,
            ProductExportTrackRecord? s57, EncPackageControls controls, IAuthorizationService permission, SendToIcEncMode? mode, CancellationToken token) {
            var canManage = (await permission.AuthorizeAsync(User, "productmanager:manage")).Succeeded;
            var canDistribute = mode == SendToIcEncMode.Simulation &&
                (await permission.AuthorizeAsync(User, "productmanager:distribute")).Succeeded;
            var pair = new[] { s101, s57 };
            var canControl = canManage && !package.S101Discarded && !package.S57Discarded && pair.All(member =>
                member is { IsManuallyFrozen: false, State: ProductState.ReadyForDistribution or ProductState.Error or ProductState.Rejected });
            var canDiscard = canManage && pair.All(member => member is { IsManuallyFrozen: false } &&
                member.State != ProductState.Rejected && ProductCandidateRecovery.CanDiscard(member.State, member.CandidatePreviousState,
                    member.CandidateEdition, member.CandidateUpdate));
            var rejected = canManage && EncPackageFailureRules.CanAcknowledge(package, s101, s57)
                ? await controls.ReadRejectedDeliveriesAsync(package.Id, token) : [];
            var canSend = canDistribute && !package.IsPaused && EncPackageStatusResolver.Resolve(package, s57, s101) == EncPackageStatus.Ready &&
                pair.All(member => member is { CandidateEdition: > 0, CandidateUpdate: >= 0 });
            return new(package.Id, package.IsPaused, package.ControlVersion, canControl && !package.IsPaused,
                canControl && package.IsPaused, canDiscard, canSend, rejected);
        }

        /// <summary>Gets one detail representation with each mapped product and its candidate shown once.</summary>
        /// <param name="name">The name of either mapped ENC member or a standalone product.</param>
        /// <param name="cancellationToken">Cancels candidate, package and artifact reads.</param>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        /// <returns>Current catalogue versions, member states and current candidate artifact links.</returns>
        [ProducesResponseType(typeof(ApiResponse<ProductResponse>), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound, "application/json")]
        [HttpGet("{name}", Name = "GetElectronicProduct")]
        public async Task<IActionResult> GetElectronicProduct(string name, CancellationToken cancellationToken = default,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
                return BadRequest("Invalid productSpecification.");
            var sw = Stopwatch.StartNew();
            var electronicProduct = ReadProduct(name, selectedSpecification);
            if (string.IsNullOrWhiteSpace(electronicProduct?.datasetName))
                return NotFound(new ApiResponse { Success = false, Message = $"No electronic product with name '{name}' was found.", DurationMs = sw.ElapsedMilliseconds });

            var pair = await ReadPackageAttributesAsync(electronicProduct, cancellationToken);
            ProductResponse detail;
            if (pair is { } mapped && mapped.Attributes.Package is { } package) {
                var members = new List<ProductDetailMemberResponse>(2) {
                    await CreateDetailMemberAsync(package.S101, mapped.S101, cancellationToken)
                };
                if (package.S57 is { } s57)
                    members.Add(await CreateDetailMemberAsync(s57, mapped.S57, cancellationToken));
                detail = new ProductResponse {
                    Name = package.SourceDatasetName, Status = mapped.Attributes.Status, ErrorMessage = package.ErrorMessage,
                    UsageBand = package.UsageBand, DisplayScale = package.DisplayScale, PackageId = package.PackageId,
                    DetectedAtUtc = package.DetectedAtUtc, BuiltAtUtc = package.BuiltAtUtc, Members = members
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
                detail = new ProductResponse {
                    Name = canonicalName, UsageBand = electronicProduct.specificUsage, DisplayScale = electronicProduct.optimumDisplayScale,
                    Status = isEnc ? ProductStatus.Error : (ProductStatus)state,
                    ErrorMessage = isEnc ? error ?? "The ENC package mapping is unavailable." : error,
                    Members = [new(canonicalName, ProductSpecificationNames.Format(specification), electronicProduct.editionNumber, electronicProduct.updateNumber,
                        electronicProduct.issueDate, track?.CandidateEdition, track?.CandidateUpdate, state,
                        track?.IsManuallyFrozen == true || current?.IsManuallyFrozen == true, false, error, track?.UpdatedAtUtc,
                        await ReadCurrentArtifactLinksAsync(track, false, cancellationToken))]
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
            track?.UpdatedAtUtc, await ReadCurrentArtifactLinksAsync(track, member.Discarded, token));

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

        /// <summary>Gets the validation artifacts for the selected bathymetric product or ENC pair.</summary>
        /// <param name="name">The name of the dataset.</param>
        /// <param name="cancellationToken">The request cancellation token.</param>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        /// <returns>All validation artifacts, including artifacts from previous candidate revisions.</returns>
        [ProducesResponseType(typeof(ApiResponse<ProductArtifactHistoryResponse[]>), StatusCodes.Status200OK, "application/json")]
        [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound, "application/json")]
        [HttpGet("{name}/artifacts/history", Name = "GetValidationArtifactHistory")]
        public async Task<IActionResult> GetValidationArtifactHistory(string name, CancellationToken cancellationToken,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null)
        {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
                return BadRequest("Invalid productSpecification.");
            var sw = Stopwatch.StartNew();
            var response = new ApiResponse<ProductArtifactHistoryResponse[]>();
            var electronicProduct = ReadProduct(name, selectedSpecification);

            if (electronicProduct is null)
            {
                response.Success = false;
                response.Message = $"No electronic product with name '{name}' was found.";
                response.DurationMs = sw.ElapsedMilliseconds;
                return NotFound(response);
            }

            var tracks = ProductSpecificationNames.TryParse(electronicProduct.productSpecification?.name, out var actual, fromCatalogue: true) &&
                actual is ProductSpecification.S102 or ProductSpecification.S122
                ? (await _workflowRepository.GetTracksAsync(electronicProduct.datasetName!, cancellationToken))
                    .Where(track => track.ProductSpecification == actual).ToArray()
                : await GetRelatedEncTracksAsync(electronicProduct, cancellationToken);
            var artifacts = new List<ProductArtifactHistoryResponse>();
            foreach (var track in tracks)
            {
                var trackArtifacts = await _workflowRepository.GetValidationArtifactHistoryAsync(track.Id, cancellationToken);
                artifacts.AddRange(trackArtifacts.Select(artifact => new ProductArtifactHistoryResponse(
                    artifact.Id,
                    artifact.TrackId,
                    artifact.RevisionId,
                    track.DatasetName,
                    ProductSpecificationNames.Format(track.ProductSpecification),
                    artifact.Kind.ToString(),
                    artifact.FileName,
                    artifact.MediaType,
                    artifact.CreatedAtUtc,
                    Url.RouteUrl(ArtifactController.DownloadRoute, new { id = artifact.Id }) ?? $"/artifact/{artifact.Id:D}/download")));
            }

            response.Data = [.. artifacts.OrderByDescending(artifact => artifact.CreatedAtUtc)];
            response.TotalHits = artifacts.Count;
            response.DurationMs = sw.ElapsedMilliseconds;
            return Ok(response);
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
            if (identity.ProductSpecification == ProductSpecification.S102 && bathymetry is not null)
                attributes.BathymetricSurface = await bathymetry.GetCurrentAsync(identity.DatasetName, cancellationToken);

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
            PairedActionsAvailable = false,
            DisplayScale = product.optimumDisplayScale,
            UsageBand = product.specificUsage,
            Edition = product.editionNumber,
            Update = product.updateNumber,
            IssueDate = product.issueDate,
            Status = track?.IsManuallyFrozen == true ? ProductStatus.Frozen : (ProductStatus)(track?.State ?? ProductState.Idle),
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
                BuiltAtUtc = activePackage?.BuiltAtUtc
            };
            return new Attributes
            {
                DatasetName = product.datasetName,
                Package = package,
                PairedActionsAvailable = s57 is not null,
                Status = status switch
                {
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
            discarded ? null : PublicExportError.For(track));

        private async Task<IReadOnlyList<ProductExportTrackRecord>> GetRelatedEncTracksAsync(ElectronicProduct electronicProduct, CancellationToken cancellationToken)
        {
            var tracks = new List<ProductExportTrackRecord>();
            foreach (var relatedDatasetName in GetRelatedDatasetNames(electronicProduct))
                tracks.AddRange(await _workflowRepository.GetTracksAsync(relatedDatasetName, cancellationToken));

            // Report history must retain stored files even after a candidate is cleared.
            return [.. tracks
                .DistinctBy(track => track.Id)
                .Where(track => track.ProductSpecification is ProductSpecification.S57 or ProductSpecification.S101)
                .OrderBy(track => track.ProductSpecification)];
        }

        private IReadOnlyList<string> GetRelatedDatasetNames(ElectronicProduct electronicProduct)
        {
            if (string.IsNullOrWhiteSpace(electronicProduct.datasetName))
                return [];

            var datasetName = electronicProduct.datasetName.Trim();
            if (ProductSpecificationNames.TryParse(electronicProduct.productSpecification?.name, out var sourceSpec, fromCatalogue: true) &&
                sourceSpec is ProductSpecification.S102 or ProductSpecification.S122)
                return [datasetName];

            var relatedDatasetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { datasetName };
            foreach (var specification in new[] { ProductSpecification.S57, ProductSpecification.S101 })
            {
                foreach (var mappedProduct in _electronicProductManager.GetMappedElectronicProducts(datasetName, specification.ToString()))
                {
                    if (!string.IsNullOrWhiteSpace(mappedProduct.datasetName))
                        relatedDatasetNames.Add(mappedProduct.datasetName.Trim());
                }
            }

            return [.. relatedDatasetNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)];
        }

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
        /// <summary>Marks eligible tracks as ChangesDetected for the specified product type.</summary>
        /// <param name="datasetNames">JSON array of dataset names of the selected type.</param>
        /// <param name="productSpecification">Use S-101, S-57 or S-102.</param>
        /// <param name="products">SQL repository for independently tracked bathymetric products.</param>
        /// <param name="encWorkflow">Resolves and marks eligible ENC members together.</param>
        /// <param name="token">Cancels the batch before it commits.</param>
        /// <returns>HTTP 204 for a processed batch, HTTP 400 for invalid input, or HTTP 409 for conflicting changes.</returns>
        [Authorize("productmanager:execute")]
        [HttpPut("changes-detected")]
        [Consumes("application/json")]
        [RequestSizeLimit(4 * 1024 * 1024)]
        public async Task<IActionResult> MarkChangesDetectedAsync([FromBody] string[] datasetNames, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification,
            [FromServices] ProductRepository products, [FromServices] ScheduledEncWorkflow encWorkflow, CancellationToken token) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
                specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102))
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");
            if (datasetNames is not { Length: <= 10_000 } || !datasetNames.All(specification == ProductSpecification.S102
                    ? BathymetricSurfaceService.IsDatasetName : ScheduledEncWorkflow.ValidName))
                return BadRequest("Provide up to 10,000 valid dataset names.");

            var names = datasetNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var actor = User.Identity?.Name ?? "Authenticated worker";
            if (specification == ProductSpecification.S102) {
                await products.MarkBathymetricChangesDetectedAsync(names, actor, token);
                return NoContent();
            }
            if (!_electronicProductManager.IsAvailable)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            return await encWorkflow.MarkChangesDetectedAsync(names, specification.Value, actor, token)
                ? NoContent() : Conflict("The selected ENC tracks changed during detection.");
        }

        /// <summary>Discards the exact current candidate or its owning pair.</summary>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        [Authorize("productmanager:manage")]
        [HttpPut("{name}/discard")]
        public async Task<IActionResult> Discard(string name, [FromServices] CandidateDiscard discard, [FromServices] IEncPackageRepository packages, CancellationToken token,
            [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CandidateDiscardRequest? request = null,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");
            var product = ExportProductResolver.Resolve(_electronicProductManager, name, selectedSpecification);
            if (product is null)
                return NotFound();
            var actor = User.Identity?.Name ?? "Authenticated operator";
            var package = await packages.GetCurrentForDatasetAsync(product.DatasetName, product.ProductSpecification, token);
            if (request?.RejectedDeliveryIds is { Length: > 0 and <= 2 } rejected && request.PackageId is Guid expectedPackage) {
                if (product.ProductSpecification != ProductSpecification.S101 || rejected.Any(id => id == Guid.Empty))
                    return BadRequest();
                var result = await packages.TryAcknowledgeFailureAsync(product.DatasetName, expectedPackage, rejected, actor,
                    TimeProvider.System.GetUtcNow().UtcDateTime, token);
                return result.Status is EncPackageFailureAcknowledgementStatus.Acknowledged or EncPackageFailureAcknowledgementStatus.AlreadyAcknowledged
                    ? NoContent() : Conflict("The selected rejection cannot be retired.");
            }
            if (request is not null && request.PackageId != package?.Id)
                return Conflict("The selected package changed.");
            var discarded = package is null ? await discard.DiscardMemberAsync(product.DatasetName, product.ProductSpecification, actor, token)
                : await discard.DiscardPackageAsync(package.Id, actor, token);
            return discarded ? NoContent() : Conflict("There is no eligible candidate.");
        }

        /// <summary>Blocks new export work and publication while preserving the current candidate.</summary>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        [Authorize("productmanager:manage")]
        [HttpPut("{name}/hold")]
        public Task<IActionResult> Hold(string name, [FromServices] IDatasetLockService locks, CancellationToken token,
            [FromServices] EncPackageControls controls, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] PackageHoldRequest? request = null,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) =>
            SetHoldAsync(name, true, locks, controls, request, productSpecification, token);

        /// <summary>Releases a manual hold so the persisted source replay can resume.</summary>
        /// <param name="productSpecification">Optional exact specification of the dataset.</param>
        [Authorize("productmanager:manage")]
        [HttpDelete("{name}/hold")]
        public Task<IActionResult> Release(string name, [FromServices] IDatasetLockService locks, CancellationToken token,
            [FromServices] EncPackageControls controls, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] PackageHoldRequest? request = null,
            [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) =>
            SetHoldAsync(name, false, locks, controls, request, productSpecification, token);

        /// <summary>Updates the exact package delivery pause using the operator's last observed version.</summary>
        private async Task<IActionResult> SetPackageHoldAsync(string name, PackageHoldRequest request, bool paused, EncPackageControls controls, CancellationToken token) {
            if (request.PackageId == Guid.Empty || request.ExpectedControlVersion < 0)
                return BadRequest();
            return await controls.SetPausedAsync(name, request.PackageId, request.ExpectedControlVersion, paused, token) is long controlVersion
                ? Ok(new { request.PackageId, Paused = paused, ControlVersion = controlVersion })
                : Conflict("The selected package changed or can no longer be paused or resumed.");
        }

        /// <summary>Resolves the product specification before applying a track hold or a paired ENC pause.</summary>
        private async Task<IActionResult> SetHoldAsync(string name, bool enabled, IDatasetLockService locks, EncPackageControls controls,
            PackageHoldRequest? request, string? productSpecification, CancellationToken token) {
            if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
                return BadRequest("productSpecification must be S-57, S-101 or S-102.");
            var catalogue = _electronicProductManager;
            if (request is not null && selectedSpecification is null)
                return await SetPackageHoldAsync(name, request, enabled, controls, token);
            var product = ExportProductResolver.Resolve(catalogue, name, selectedSpecification);
            if (product is null)
                return NotFound();
            if (request is not null) {
                var source = ExportProductResolver.ResolveEncSource(catalogue, product);
                return source is null ? Conflict("A package pause requires an ENC source.")
                    : await SetPackageHoldAsync(source, request, enabled, controls, token);
            }
            await using var gate = await locks.TryAcquireAsync(ProductTrackLockKey.For(product.DatasetName, product.ProductSpecification), token);
            if (gate is null)
                return Conflict("The selected product is busy.");
            var track = await _workflowRepository.GetTrackAsync(product.DatasetName, product.ProductSpecification, token);
            if (!enabled) {
                if (track is { IsManuallyFrozen: true } &&
                    !await _workflowRepository.ClearManualFreezeAsync(track.Id, User.Identity?.Name, TimeProvider.System.GetUtcNow().UtcDateTime, token))
                    return Conflict("The previous execution lease must expire before this hold can be released.");
                return NoContent();
            }
            if (track is null) {
                var version = await catalogue.ReadElectronicProductVersionAsync(product.DatasetName, product.ProductSpecification.ToString(), token);
                if (version?.Edition is not int edition || version.Update is not int update)
                    return Conflict("No current published version is available.");
                var engine = product.ProductSpecification == ProductSpecification.S102 ? ExportEngineKind.Hdf5 : ExportEngineKind.IsoIec8211;
                track = await _workflowRepository.GetOrCreateTrackAsync(product.DatasetName, product.ProductSpecification, engine, edition, update, token);
            }
            if (track.IsManuallyFrozen)
                return NoContent();
            if (track.State == ProductState.InTransit || !await _workflowRepository.SetManualFreezeAsync(track.Id, User.Identity?.Name, TimeProvider.System.GetUtcNow().UtcDateTime, token))
                return Conflict("The product state prevents a hold.");
            return NoContent();
        }
    }
}

/// <summary>Optionally pins a discard to a package or supplies exact rejected deliveries to retire.</summary>
public sealed record CandidateDiscardRequest(Guid? PackageId, Guid[]? RejectedDeliveryIds);

/// <summary>Identifies the exact package and its current delivery control version.</summary>
public sealed record PackageHoldRequest(Guid PackageId, long ExpectedControlVersion);
