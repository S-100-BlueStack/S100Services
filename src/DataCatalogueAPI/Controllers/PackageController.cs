using Asp.Versioning;
using DataCatalague.Api.Configuration;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Commands;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using Eventuous;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using DataCatalague.Api.Services;
using IO = System.IO;
using System.ComponentModel.DataAnnotations;

namespace DataCatalague.Api.Controllers
{
    [Authorize(Policy = "datacatalogue:access")]
    [ApiController]
    [ApiVersion(ApiVersions.V1Text)]
    [Route("v{version:apiVersion}/packages")]
    [Produces("application/json")]
    public sealed class PackageController(IEventStore eventstore, PackageRepository packageRepository, PackageGeometryService geometryService, PackageCreationService creationService, DispatcherResourceService resources, PipelineAssignmentIndex assignments, IOptions<PackagesOptions> options, ILogger<PackageController> logger) : ControllerBase
    {
        private const int DefaultPageSize = 20;

        private readonly PackageGeometryService _geometryService = geometryService;

        readonly StreamNameMap _streamNameMap = new();

        private readonly IEventStore _eventStore = eventstore;

        private readonly PackageRepository _packageRepository = packageRepository;

        private readonly IOptions<PackagesOptions> _options = options;

        private readonly ILogger<PackageController> _logger = logger;


        /// <summary>Creates a package with supplied simplified coverage, or calculates missing coverage only when explicitly enabled. Archive imports derive their own geometry.</summary>
        /// <param name="request">A supplied EsriJSON polygon always takes precedence over optional detailed geometry. To calculate missing coverage, supply details and calculateSimplifiedAoiIfMissing=true. For archive import supply category, upload-issued absoluteUri and importFromArchive=true.</param>
        /// <param name="cancellationToken">Cancels source reading and work before geometry commits.</param>
        /// <returns>The created package, including its stored source archive URI when imported.</returns>
        [HttpPost()]
        [Consumes("application/json")]
        [ProducesResponseType<PackageResponse>(StatusCodes.Status201Created)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public Task<ActionResult<PackageResponse>> CreatePackage([FromBody] CreatePackageRequest request, CancellationToken cancellationToken)
            => this.CreatePackageCore(request, cancellationToken, PackageHistoryActor.FromPrincipal(this.User));

        // Initialization is a known internal operation, not an authenticated HTTP request.
        internal Task<ActionResult<PackageResponse>> CreateSamplePackage(CreatePackageRequest request, CancellationToken cancellationToken)
            => this.CreatePackageCore(request, cancellationToken, PackageHistoryActor.SystemActor);

        private async Task<ActionResult<PackageResponse>> CreatePackageCore(CreatePackageRequest request, CancellationToken cancellationToken, string? actor) {
            if (request is null) { return this.Problem(title: "Invalid package request.", statusCode: StatusCodes.Status400BadRequest); }

            // Sample initialization bypasses MVC, so the shared creation path must validate.
            var validationErrors = new List<ValidationResult>();
            if (!Validator.TryValidateObject(request, new ValidationContext(request), validationErrors, validateAllProperties: true)
                || !Uri.TryCreate(request.AbsoluteUri, UriKind.Absolute, out _)) {
                return this.BadRequest(new ProblemDetails {
                    Title = "Invalid package request.",
                    Detail = string.Join(" ", validationErrors.Select(error => error.ErrorMessage))
                });
            }

            try {
                var state = await creationService.CreateAsync(request, cancellationToken, actor);
                this._logger.LogInformation("Created package {PackageId}. ShortId: {ShortId}, Category: {Category}, User: {User}.", state.Id, state.MetaData?.ShortId, request.Category, actor);
                return this.CreatedAtRoute("GetPackage.V1", new { id = state.Id!.Value, version = ApiVersions.V1RouteValue }, Map(state));
            }
            catch (PackageCreationException exception) {
                var status = exception.Error switch {
                    PackageCreationError.Validation => StatusCodes.Status400BadRequest,
                    PackageCreationError.Conflict => StatusCodes.Status409Conflict,
                    PackageCreationError.NotFound => StatusCodes.Status404NotFound,
                    _ => StatusCodes.Status500InternalServerError,
                };
                return this.Problem(title: exception.Message, detail: exception.Detail, statusCode: status);
            }
        }

        /// <summary>Lists a bounded page of retained packages, optionally filtered by text, category, AOI and pipeline assignment.</summary>
        /// <param name="category">An exact category identifier; omitted values include all categories.</param>
        /// <param name="geometry">Optional Esri JSON envelope or polygon with an explicit spatialReference (wkid or wkt).</param>
        /// <param name="page">One-based page number, default 1.</param>
        /// <param name="pageSize">Number of packages per page, from 1 to 200; default 20.</param>
        /// <param name="pipelineId">Optional exact pipeline ID; combined with the other filters.</param>
        /// <param name="hasPipeline">Optional: true for packages with active bindings, false for packages without active bindings.</param>
        /// <param name="assignmentStatus">Optional exact effective assignment status, intersected with the other filters.</param>
        /// <param name="q">Optional single literal value of at most 200 decoded UTF-16 code units. After trimming, matches the exact catalogue ID or a case-insensitive substring in ShortId, Title, RefId or Source. Empty values browse.</param>
        /// <param name="cancellationToken">Cancels the spatial query and metadata listing.</param>
        /// <returns>Matching packages in ordinal catalogue identifier order, the total count before pagination and the normalized appliedQuery when q was supplied.</returns>
        [HttpGet]
        [ProducesResponseType<PackageListResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<PagedResponse<PackageResponse>>> GetPackages(CancellationToken cancellationToken, [FromQuery] string? category = null, [FromQuery, StringLength(16384)] string? geometry = null, [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, PackageRepository.MaximumPageSize)] int pageSize = DefaultPageSize, [FromQuery] bool? hasPipeline = null, [FromQuery] string? pipelineId = null, [FromQuery] string? assignmentStatus = null, [FromQuery] string? q = null) {
            if (this.Request.Query.TryGetValue(nameof(assignmentStatus), out var statusFilter) &&
                (statusFilter.Count != 1 || assignmentStatus is not ("assigned" or "notAssigned" or "discarded"))) {
                this.ModelState.AddModelError(nameof(assignmentStatus), "Supply assigned, notAssigned or discarded.");
                return this.ValidationProblem(this.ModelState);
            }
            // MVC can coerce a present empty value to null and bind only one of several values.
            q = null;
            if (this.Request.Query.TryGetValue(nameof(q), out var values) &&
                (values.Count != 1 || !PackageSearchQuery.TryNormalize(values[0] ?? string.Empty, out q))) {
                this.ModelState.AddModelError(nameof(q), "Supply one value of at most 200 UTF-16 code units without control characters or invalid Unicode.");
                return this.ValidationProblem(this.ModelState);
            }

            try {
                var result = await this._packageRepository.GetPackagesAsync(category, cancellationToken, geometry, page, pageSize, hasPipeline, pipelineId, assignmentStatus, q);
                cancellationToken.ThrowIfCancellationRequested();
                var items = result.Items.Select(this.Map).ToArray();
                cancellationToken.ThrowIfCancellationRequested();
                if (q is not null) {
                    this.Response.Headers.CacheControl = "no-store";
                }

                return this.Ok(new PackageListResponse {
                    Items = items,
                    AppliedQuery = q,
                    Page = page,
                    PageSize = pageSize,
                    TotalCount = result.TotalCount,
                });
            }
            catch (InvalidDataException exception) {
                this.ModelState.AddModelError(nameof(geometry), exception.Message);
                return this.ValidationProblem(this.ModelState);
            }
        }

        /// <summary>Gets a package and all its active pipeline assignments, independently of AOI filters.</summary>
        /// <param name="id">The package identifier.</param>
        /// <param name="cancellationToken">Cancels the event-state read.</param>
        /// <returns>Current package metadata, assignment status and active pipeline binding identifiers.</returns>
        [HttpGet("{id}", Name = "GetPackage.V1")]
        [ProducesResponseType<PackageResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<PackageResponse>> GetPackage(string id, CancellationToken cancellationToken) {
            ArgumentNullException.ThrowIfNullOrEmpty(id);

            if (!await this._eventStore.StreamExists(this._streamNameMap.GetStreamName(new PackageId(id)), cancellationToken)) {
                return this.Problem(title: "Package not found.", detail: $"No package exists with identifier {id}.", statusCode: StatusCodes.Status404NotFound);
            }
            try {
                var stream = await this._eventStore.LoadState<PackageState, PackageId>(this._streamNameMap, new(id), true, cancellationToken);
                return this.Ok(Map(stream.State));
            }
            catch (StreamNotFound) {
                this._logger.LogInformation("Package {id} was not found.", id);

                return this.Problem(
                    title: "Package not found.",
                    detail: $"No package exists with identifier {id}.",
                    statusCode: StatusCodes.Status404NotFound);
            }
        }

        /// <summary>Lists a bounded page of current package AOIs, optionally including every detail group.</summary>
        /// <param name="cancellationToken">Cancels filtering and geometry reads.</param>
        /// <param name="category">Optional exact category ID.</param>
        /// <param name="geometry">Optional Esri JSON envelope or polygon with an explicit spatial reference; intersects the current AOI.</param>
        /// <param name="page">One-based page number; default 1.</param>
        /// <param name="pageSize">Page size from 1 to 200; default 20.</param>
        /// <param name="hasPipeline">True for assigned packages, false for unassigned, or omitted for both.</param>
        /// <param name="pipelineId">Optional exact pipeline assignment, combined with the other filters.</param>
        /// <param name="includeDetails">False returns only the simplified AOI; true also returns all stored points, curves and surfaces.</param>
        /// <returns>Package IDs and geometry with the matching count before pagination, ordered by package ID.</returns>
        /// <remarks>Only the selected page is hydrated. Simplified means the stored AOI, without reducing detail vertices. A missing referenced row fails the whole read.</remarks>
        [HttpGet("geometry")]
        [ProducesResponseType<PagedResponse<PackageGeometryItemResponse>>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<PagedResponse<PackageGeometryItemResponse>>> GetGeometries(CancellationToken cancellationToken, [FromQuery] string? category = null, [FromQuery, StringLength(16384)] string? geometry = null, [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, PackageRepository.MaximumPageSize)] int pageSize = DefaultPageSize, [FromQuery] bool? hasPipeline = null, [FromQuery] string? pipelineId = null, [FromQuery] bool includeDetails = false) {
            try {
                return this.Ok(await this._geometryService.GetPageAsync(category, cancellationToken, geometry, page, pageSize, hasPipeline, pipelineId, includeDetails));
            }
            catch (InvalidDataException exception) {
                this.ModelState.AddModelError(nameof(geometry), exception.Message);
                return this.ValidationProblem(this.ModelState);
            }
            catch (Exception exception) when (exception is not OperationCanceledException) {
                this._logger.LogError(exception, "Could not read package geometry page. Category: {Category}, PipelineId: {PipelineId}, Page: {Page}, PageSize: {PageSize}, IncludeDetails: {IncludeDetails}.", category, pipelineId, page, pageSize, includeDetails);
                return this.Problem(title: "Could not retrieve package geometries.", statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        /// <summary>Gets the package's current AOI and complete detailed coordinates as Esri JSON objects.</summary>
        /// <param name="id">The existing package identifier.</param>
        /// <param name="cancellationToken">Cancels the package read and geometry queries.</param>
        /// <returns>The AOI and every detailed point, curve and surface, including stored spatial references.</returns>
        /// <remarks>Absent groups are null, except points which is an empty array. A missing referenced row returns 500 rather than partial geometry.</remarks>
        [HttpGet("{id}/geometry")]
        [ProducesResponseType<PackageGeometryResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<PackageGeometryResponse>> GetGeometry(string id, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(id)) {
                this.ModelState.AddModelError(nameof(id), "A package identifier is required.");
                return this.ValidationProblem(this.ModelState);
            }
            try {
                var geometry = await this._geometryService.GetAsync(id, cancellationToken);
                if (geometry is null) {
                    return this.Problem(title: "Package not found.", detail: $"No package exists with identifier {id}.", statusCode: StatusCodes.Status404NotFound);
                }
                return this.Ok(geometry);
            }
            catch (Exception exception) when (exception is not OperationCanceledException) {
                this._logger.LogError(exception, "Could not read package geometry. PackageId: {PackageId}.", id);
                return this.Problem(title: "Could not retrieve package geometry.", statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        /// <summary>Replaces the package's complete detail geometry and recomputes its rectangular AOI.</summary>
        /// <param name="id">The existing package identifier.</param>
        /// <param name="request">Esri JSON strings for the AOI fallback and detail groups; omitted groups are removed.</param>
        /// <param name="cancellationToken">Cancels work before the geometry transaction commits.</param>
        /// <returns>The updated package metadata; read coordinates through GET geometry.</returns>
        [HttpPut("{id}/geometry")]
        [Consumes("application/json")]
        [ProducesResponseType<PackageResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<PackageResponse>> AddGeometry(string id, [FromBody] AddPackageGeometryRequest request, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(id)) {
                this.ModelState.AddModelError(nameof(id), "A package identifier is required.");
                return this.ValidationProblem(this.ModelState);
            }

            var actor = PackageHistoryActor.FromPrincipal(this.User);
            this._logger.LogInformation("Replacing package geometry. PackageId: {PackageId}, User: {User}, HasPoints: {HasPoints}, HasCurves: {HasCurves}, HasSurfaces: {HasSurfaces}.", id, actor, request?.Points is not null, request?.Curves is not null, request?.Surfaces is not null);
            try {
                var state = await this._geometryService.ReplaceAsync(id, request!, cancellationToken, actor);
                if (state is null) {
                    return this.Problem(title: "Package not found.", detail: $"No package exists with identifier {id}.", statusCode: StatusCodes.Status404NotFound);
                }
                return this.Ok(Map(state));
            }
            catch (InvalidDataException exception) {
                this.ModelState.AddModelError(nameof(request), exception.Message);
                return this.ValidationProblem(this.ModelState);
            }
        }

        [HttpPost("repository")]
        [Consumes("multipart/form-data")]
        [ProducesResponseType<FileResponse>(StatusCodes.Status201Created)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<FileResponse>> UploadFile([FromForm] UploadFileRequest request, CancellationToken cancellationToken) {
            if (request?.File is null || request.File.Length == 0) {
                return this.Problem(
                    title: "Invalid package",
                    detail: "The uploaded ZIP file is empty.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            if (!string.Equals(Path.GetExtension(request.File.FileName), ".zip", StringComparison.OrdinalIgnoreCase)) {
                return this.Problem(
                    title: "Invalid package",
                    detail: "The uploaded file must be a ZIP archive.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            await using IO.Stream stream = request.File.OpenReadStream();

            var fileRef = await resources.StoreFileAsync(stream, request.File.FileName, cancellationToken);

            return this.StatusCode(StatusCodes.Status201Created, new FileResponse {
                AbsoluteUri = $"database://{fileRef}",
            });
        }

        private PackageResponse Map(Domain.PackageState state) {
            var assignment = state.AssignmentSnapshot ?? assignments.GetSnapshot(state.Id!.Value);
            return new() {
                Id = state.Id,
                Category = state.Category,
                FileName = state.FileName,
                AbsoluteUri = state.AbsoluteUri?.Scheme == "database" ? state.AbsoluteUri.GetLeftPart(UriPartial.Authority) : state.AbsoluteUri?.AbsolutePath,
                Severity = state.Severity,
                MetaData = state.MetaData,
                Descriptions = state.Descriptions,
                Charts = state.Charts,
                DisplayScale = state.DisplayScale,
                LastUpdatedUtc = state.LastUpdatedUtc,
                AssignmentStatus = assignment.Status,
                PipelineBindings = assignment.PipelineIds.Select(pipelineId => new PackagePipelineBindingResponse($"{state.Id.Value}::{pipelineId}", pipelineId)).ToArray(),
            };
        }

    }
}
