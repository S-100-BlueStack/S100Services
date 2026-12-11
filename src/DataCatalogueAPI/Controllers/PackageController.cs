using System.Buffers;
using System.Text;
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
    public sealed class PackageController(IEventStore eventstore, PackageRepository packageRepository, PackageGeometryService geometryService, PackageCreationService creationService, DispatcherResourceService resources, PipelineAssignmentIndex assignments, PackageEditorService editor, IOptions<PackagesOptions> options, ILogger<PackageController> logger) : ControllerBase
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
        /// <param name="includeEditContext">True adds editContext with the original metadata and severity, revision, and comparison. The response is non-cacheable.</param>
        /// <param name="contractVersion">Exact query value 1 (default) or 2. Requires includeEditContext=true. Version 2 adds descriptionEdit and, in scope, the retained original descriptionSnapshot and descriptions comparison.</param>
        /// <returns>Current package metadata, assignment status and active pipeline binding identifiers.</returns>
        [PackageEditContractAttribute(requiresEditContext: true)]
        [HttpGet("{id}", Name = "GetPackage.V1")]
        [ProducesResponseType<PackageResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<PackageResponse>> GetPackage(string id, CancellationToken cancellationToken, [FromQuery] bool includeEditContext = false, [FromQuery] string? contractVersion = null) {
            ArgumentNullException.ThrowIfNullOrEmpty(id);

            if (this.Request.Query.TryGetValue(nameof(includeEditContext), out var editFlags) && editFlags.Count != 1) {
                this.Response.Headers.CacheControl = "no-store";
                return this.Problem(title: "Supply includeEditContext once.", statusCode: StatusCodes.Status400BadRequest);
            }

            if (includeEditContext) {
                this.Response.Headers.CacheControl = "no-store";
                try {
                    var snapshot = editor.Read(id, cancellationToken, PackageEditContract.Read(this.Request.Query)!.Value);
                    return snapshot is null ? this.Problem(title: "Package not found.", statusCode: StatusCodes.Status404NotFound)
                        : this.Ok(this.Map(snapshot.State, snapshot.Context));
                }
                catch (Exception exception) when (exception is not OperationCanceledException) {
                    return this.PackageEditFailure("read", id, exception);
                }
            }

            var packageId = new PackageId(id);
            if (!await this.PackageStreamExistsAsync(packageId, cancellationToken)) {
                return this.Problem(title: "Package not found.", detail: $"No package exists with identifier {id}.", statusCode: StatusCodes.Status404NotFound);
            }
            try {
                var state = await this.LoadPackageStateAsync(packageId, cancellationToken);
                return this.Ok(Map(state));
            }
            catch (StreamNotFound) {
                this._logger.LogInformation("Package {id} was not found.", id);

                return this.Problem(
                    title: "Package not found.",
                    detail: $"No package exists with identifier {id}.",
                    statusCode: StatusCodes.Status404NotFound);
            }
        }

        /// <summary>Reads ordinary authoritative Package metadata for distinct exact canonical IDs.</summary>
        /// <param name="request">Between 1 and 200 distinct IDs, each at most 200 decoded UTF-16 code units.</param>
        /// <param name="cancellationToken">Cancels validation and event-state reads.</param>
        /// <returns>Found Packages and genuinely missing IDs, each in relative request order.</returns>
        /// <remarks>
        /// Read-only JSON POST, maximum 256 KiB. Requires the catalogue access policy (Windows SSO).
        /// Responses use Cache-Control: no-store. IDs use ordinal equality without normalization or alias lookup.
        /// Edit context is omitted. Each Package is read independently; the batch has no shared snapshot.
        /// </remarks>
        [HttpPost("metadata/batch")]
        [Consumes("application/json")]
        [RequestSizeLimit(PackageMetadataBatchBodyLimitAttribute.MaximumBytes)]
        [PackageMetadataBatchBodyLimit]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None, Order = -3000)]
        [ProducesResponseType<PackageMetadataBatchResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
        [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<PackageMetadataBatchResponse>> ReadPackageMetadataBatch(
            [FromBody] PackageMetadataBatchRequest request, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            var unique = new HashSet<string>(StringComparer.Ordinal);
            var ids = new List<string>(request.PackageIds.Length);
            foreach (var id in request.PackageIds) {
                cancellationToken.ThrowIfCancellationRequested();
                if (id is null || !IsValidMetadataBatchId(id) || !unique.Add(id)) {
                    this.ModelState.AddModelError("packageIds",
                        "Supply distinct canonical IDs of at most 200 UTF-16 code units, without outer whitespace, control characters, invalid Unicode or '::'.");
                    return this.ValidationProblem(this.ModelState);
                }
                ids.Add(id);
            }

            var items = new List<PackageResponse>(ids.Count);
            var missing = new List<string>();
            try {
                // Event reads copy in-memory snapshots under the store's lock. Read sequentially.
                foreach (var id in ids) {
                    cancellationToken.ThrowIfCancellationRequested();
                    var state = await this.ReadMetadataBatchStateAsync(new PackageId(id), cancellationToken);
                    if (state is null) {
                        missing.Add(id);
                        continue;
                    }
                    if (!string.Equals(state.Id?.Value, id, StringComparison.Ordinal)) {
                        throw new InvalidDataException("Package event state does not match the requested identity.");
                    }
                    items.Add(this.Map(state));
                }

                cancellationToken.ThrowIfCancellationRequested();
                this._logger.LogDebug("Read Package metadata batch. Requested: {RequestedCount}, Found: {FoundCount}, Missing: {MissingCount}.",
                    ids.Count, items.Count, missing.Count);
                return this.Ok(new PackageMetadataBatchResponse(items, missing));
            }
            catch (Exception exception) when (exception is not OperationCanceledException) {
                cancellationToken.ThrowIfCancellationRequested();
                this._logger.LogError("Package metadata batch failed. Requested: {RequestedCount}, ErrorType: {ErrorType}.",
                    ids.Count, exception.GetType().Name);
                return this.Problem(title: "Could not read the Package metadata batch.", statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        private Task<bool> PackageStreamExistsAsync(PackageId id, CancellationToken cancellationToken)
            => this._eventStore.StreamExists(this._streamNameMap.GetStreamName(id), cancellationToken);

        private async Task<PackageState> LoadPackageStateAsync(PackageId id, CancellationToken cancellationToken)
            => (await this._eventStore.LoadState<PackageState, PackageId>(this._streamNameMap, id, true, cancellationToken)).State;

        private async Task<PackageState?> ReadMetadataBatchStateAsync(PackageId id, CancellationToken cancellationToken) {
            if (!await this.PackageStreamExistsAsync(id, cancellationToken)) {
                return null;
            }

            try {
                return await this.LoadPackageStateAsync(id, cancellationToken);
            }
            catch (StreamNotFound) {
                // The same Package stream can disappear after the existence check.
                return null;
            }
        }

        private static bool IsValidMetadataBatchId(string id) {
            if (string.IsNullOrWhiteSpace(id) || id.Length > PackageMetadataBatchRequest.MaximumIdLength || id != id.Trim()
                || id.Contains("::", StringComparison.Ordinal)) {
                return false;
            }

            var remaining = id.AsSpan();
            while (!remaining.IsEmpty) {
                if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done || Rune.IsControl(rune)) {
                    return false;
                }
                remaining = remaining[consumed..];
            }
            return true;
        }

        /// <summary>Conditionally edits current Package metadata, Severity and opt-in descriptions in one event-store append.</summary>
        /// <param name="id">Canonical package identifier.</param>
        /// <param name="request">A required expectedRevision plus at least one editable field: sparse metaData, exact JSON uint64 severity or an ordered descriptions array (version 2 only).</param>
        /// <param name="contractVersion">Exact query value 1 (default) or 2. Version 2 acknowledges the version in the edit context.</param>
        /// <param name="cancellationToken">Cancels request work before the append commits.</param>
        /// <remarks>UTF-8 JSON, maximum 16384 bytes for version 1 or 65536 for version 2. Use the editRevision from GET with includeEditContext=true. GeneralSubmission permits title, type, source and refId, including null to clear. Other supported categories permit a nonblank title and Severity only. Both permit uint64 severity from 0 to 18446744073709551615. Version 2 permits GeneralSubmission descriptions (16 entries, 8192 serialized bytes per snapshot). Entries may reference a zero-based currentIndex with optional language and plain text, restore an originalIndex alone, or supply both language and plain text. Omit descriptions to preserve, send [] to clear, or omit language/text on a currentIndex to retain its exact value. Unknown or duplicate names are rejected. A valid same-value edit returns 200 without adding events.</remarks>
        /// <returns>The committed Package and its editContext, including its new revision if values changed.</returns>
        [HttpPatch("{id}")]
        [PackageEditContractAttribute]
        [Consumes("application/json")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None, Order = -3000)]
        [ProducesResponseType<PackageResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public ActionResult<PackageResponse> EditPackage(string id, [FromBody] PackageEditRequest request, CancellationToken cancellationToken, [FromQuery] string? contractVersion = null) {
            var actor = PackageHistoryActor.FromPrincipal(this.User);
            if (actor is null) {
                return this.Problem(title: "An authenticated named account is required.", statusCode: StatusCodes.Status403Forbidden);
            }

            try {
                var snapshot = editor.Edit(id, request, actor, cancellationToken);
                return snapshot is null ? this.Problem(title: "Package not found.", statusCode: StatusCodes.Status404NotFound)
                    : this.Ok(this.Map(snapshot.State, snapshot.Context));
            }
            catch (PackageEditValidationException exception) {
                return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (PackageEditConflictException exception) {
                var problem = new ProblemDetails { Title = exception.Message, Status = StatusCodes.Status409Conflict };
                problem.Extensions["reason"] = exception.Reason;
                return this.Conflict(problem);
            }
            catch (Exception exception) when (exception is not OperationCanceledException) {
                return this.PackageEditFailure("write", id, exception);
            }
        }

        private ObjectResult PackageEditFailure(string operation, string id, Exception exception) {
            this._logger.LogError("Package edit {Operation} failed. PackageId: {PackageId}, ErrorType: {ErrorType}.",
                operation, id, exception.GetType().Name);
            return this.Problem(title: "Could not complete the Package edit request.", statusCode: StatusCodes.Status500InternalServerError);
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
        /// <param name="includeEditContext">Supply true for the revision, field modes and Original comparison, or false for the ordinary response.</param>
        /// <param name="includeOriginal">Supply true with includeEditContext=true to include stored Original coordinates.</param>
        /// <remarks>Absent groups are null, except points which is an empty array. A missing current referenced row returns 500. Opt-in context reads use Cache-Control: no-store.</remarks>
        [HttpGet("{id}/geometry")]
        [ProducesResponseType<PackageGeometryEditResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<PackageGeometryResponse>> GetGeometry(string id, CancellationToken cancellationToken,
            [FromQuery] string? includeEditContext = null, [FromQuery] string? includeOriginal = null) {
            if (this.ControllerContext.HttpContext is { } http) {
                var query = http.Request.Query;
                var edit = ReadGeometryFlag(query, "includeEditContext");
                var original = ReadGeometryFlag(query, "includeOriginal");
                if (!edit.Valid || !original.Valid || original.Present && !edit.Enabled ||
                    edit.Enabled && query.ContainsKey(PackageEditContract.QueryName)) {
                    http.Response.Headers.CacheControl = "no-store";
                    return PackageGeometryPatchAttribute.Problem(PackageGeometryEdit.InvalidRequest());
                }
                if (edit.Enabled) {
                    http.Response.Headers.CacheControl = "no-store";
                    try {
                        var geometryEditor = http.RequestServices.GetRequiredService<PackageGeometryEditorService>();
                        var response = await geometryEditor.ReadAsync(id, original.Enabled, cancellationToken);
                        return response is null
                            ? this.Problem(title: "Package not found.", statusCode: StatusCodes.Status404NotFound)
                            : this.Ok(response);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException) {
                        this._logger.LogError("Could not read the geometry edit context. PackageId: {PackageId}, ErrorType: {ErrorType}.",
                            id, exception.GetType().Name);
                        return PackageGeometryPatchAttribute.Problem(new("geometryPersistenceFailed", 500));
                    }
                }
            }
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

        private static (bool Present, bool Valid, bool Enabled) ReadGeometryFlag(IQueryCollection query, string name) {
            if (!query.TryGetValue(name, out var values)) { return (false, true, false); }
            if (values.Count != 1) { return (true, false, false); }
            if (string.Equals(values[0], "true", StringComparison.OrdinalIgnoreCase)) { return (true, true, true); }
            return (true, string.Equals(values[0], "false", StringComparison.OrdinalIgnoreCase), false);
        }

        /// <summary>Conditionally edits independent Package geometry fields using the shared edit revision.</summary>
        [HttpPatch("{id}/geometry")]
        [Consumes("application/json")]
        [PackageGeometryPatch]
        [PackageGeometryPatchResult]
        [ProducesResponseType<PackageGeometryEditResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
        [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<PackageGeometryEditResponse>> PatchGeometry(string id,
            [FromBody] PackageGeometryEditRequest request, [FromServices] PackageGeometryEditorService geometryEditor,
            CancellationToken cancellationToken) {
            if (PackageHistoryActor.FromPrincipal(this.User) is not { } actor) { return this.Forbid(); }
            if (string.IsNullOrWhiteSpace(id)) { return PackageGeometryPatchAttribute.Problem(PackageGeometryEdit.InvalidRequest()); }
            try {
                var response = await geometryEditor.EditAsync(id, request, actor, cancellationToken);
                return response is null
                    ? this.Problem(title: "Package not found.", statusCode: StatusCodes.Status404NotFound)
                    : this.Ok(response);
            }
            catch (PackageGeometryEditException exception) {
                return PackageGeometryPatchAttribute.Problem(exception);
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

        private PackageResponse Map(Domain.PackageState state) => this.Map(state, null);

        private PackageResponse Map(Domain.PackageState state, PackageEditContextResponse? editContext) {
            var assignment = state.AssignmentSnapshot ?? assignments.GetSnapshot(state.Id!.Value);
            if (editContext is not null) {
                assignment = assignment with { Discarded = state.IsDiscarded };
            }
            return new() {
                Id = state.Id,
                Category = state.Category,
                FileName = PackageSourceReference.FileNameForResponse(state.FileName, state.AbsoluteUri),
                AbsoluteUri = PackageSourceReference.ForResponse(state.AbsoluteUri),
                Severity = state.Severity,
                MetaData = state.MetaData,
                EditContext = editContext,
                Descriptions = state.Descriptions?.ToArray(),
                Charts = state.Charts,
                DisplayScale = state.DisplayScale,
                LastUpdatedUtc = state.LastUpdatedUtc,
                AssignmentStatus = assignment.Status,
                PipelineBindings = assignment.PipelineIds.Select(pipelineId => new PackagePipelineBindingResponse($"{state.Id.Value}::{pipelineId}", pipelineId)).ToArray(),
            };
        }

    }
}
