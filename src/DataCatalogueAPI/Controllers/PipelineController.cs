using Asp.Versioning;
using DataCatalague.Api.Configuration;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using Eventuous;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Http.Features;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using NanoidDotNet;
using DataCatalague.Api.Services;
using DataCatalague.Api.Diagnostics;
using System.ComponentModel.DataAnnotations;

namespace DataCatalague.Api.Controllers.V1
{
    namespace DataCatalague.Api.Controllers
    {
        [Authorize(Policy = "datacatalogue:access")]
        [ApiController]
        [ApiVersion(ApiVersions.V1Text)]
        [Route("v{version:apiVersion}/pipelines")]
        [Produces("application/json")]
        public sealed class PipelineController(IEventStore eventstore, ICommandService<PipelineState> servicePipeline, DispatchRepository dispatchRepository, IPipelineRepository pipelineRepository, WorkspaceService workspaceService, IOptions<DispatcherOptions> options, ArcGisDispatcher dispatcher, ILogger<PipelineController> logger) : ControllerBase
        {
            private const int DefaultPageSize = 20;
            private const string WorkspaceLockRoute = "{id}/workspaces/{workspace}/lock";

            readonly StreamNameMap _streamNameMap = new();

            private readonly IEventStore _eventStore = eventstore;

            private readonly ICommandService<PipelineState> _servicePipeline = servicePipeline;

            private readonly DispatchRepository _dispatchRepository = dispatchRepository;

            private readonly IOptions<DispatcherOptions> _options = options;

            private readonly ArcGisDispatcher _dispatcher = dispatcher;

            private readonly ILogger<PipelineController> _logger = logger;

            /// <summary>Lists all pipelines in catalogue identifier order.</summary>
            /// <param name="cancellationToken">Cancels the pipeline listing.</param>
            /// <returns>All pipelines using the same response envelope as categories and packages.</returns>
            [HttpGet]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<PagedResponse<PipelineResponse>>(StatusCodes.Status200OK)]
            public async Task<ActionResult<PagedResponse<PipelineResponse>>> GetPipelines(CancellationToken cancellationToken) {
                var pipelines = await pipelineRepository.GetPipelinesAsync(cancellationToken);
                return this.Ok(new PagedResponse<PipelineResponse> {
                    Items = await workspaceService.DescribePipelinesAsync(pipelines, cancellationToken),
                    Page = 1,
                    PageSize = Math.Max(DefaultPageSize, pipelines.Count),
                    TotalCount = pipelines.Count,
                });
            }

            [HttpPost]
            [Consumes("application/json")]
            [ProducesResponseType<PipelineResponse>(StatusCodes.Status201Created)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
            public async Task<ActionResult<PipelineResponse>> Create([FromBody] CreatePipelineRequest request, CancellationToken cancellationToken) {
                if (request is null || string.IsNullOrWhiteSpace(request.DisplayName) || string.IsNullOrWhiteSpace(request.Description)) {
                    return this.Problem(title: "Pipeline display name and description are required.", statusCode: StatusCodes.Status400BadRequest);
                }
                var displayName = request.DisplayName.Trim();
                var description = request.Description.Trim();

                var cmd = await this._servicePipeline.Handle(new PipelineCommands.Create(CreateStreamId(), displayName, description), cancellationToken);

                if (cmd.Exception is WrongVersion) { return this.Problem(title: "Pipeline changed; retry the request.", statusCode: StatusCodes.Status409Conflict); }
                if (!cmd.Success) {
                    this._logger.LogError(cmd.Exception, "Could not save pipeline changes.");
                    return this.Problem(title: "Could not save pipeline changes.", statusCode: StatusCodes.Status500InternalServerError);
                }

                var result = cmd.Get()!;

                this._logger.LogInformation("Created pipeline {id}.", result.State.Id);

                var route = this.CreatedAtRoute(
                    "GetPipeline.V1",
                    new { id = result.State.Id!.Value, version = ApiVersions.V1RouteValue },
                    await workspaceService.DescribePipelineAsync(result.State, cancellationToken));

                return route;
            }


            [HttpGet("{id}", Name = "GetPipeline.V1")]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<PipelineResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            public async Task<ActionResult<PipelineResponse>> GetPipeline(string id, CancellationToken cancellationToken) {
                ArgumentNullException.ThrowIfNullOrEmpty(id);

                if (!await this._eventStore.StreamExists(this._streamNameMap.GetStreamName(new PipelineId(id)), cancellationToken)) {
                    return this.NotFound(new ProblemDetails { Title = "Pipeline not found.", Detail = $"No pipeline exists with identifier {id}." });
                }
                var pipeline = await this._eventStore.LoadState<PipelineState, PipelineId>(this._streamNameMap, new(id), true, cancellationToken);
                return this.Ok(await workspaceService.DescribePipelineAsync(pipeline.State, cancellationToken));
            }


            /// <summary>Creates a workspace polygon in this pipeline.</summary>
            [HttpPost("{id}/workspaces")]
            [ProducesResponseType<PipelineResponse>(StatusCodes.Status201Created)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
            public async Task<ActionResult<PipelineResponse>> AddWorkspace(string id, [FromBody] AddWorkspaceRequest request, CancellationToken cancellationToken) {
                try {
                    this._logger.LogInformation("Creating workspace. PipelineId: {PipelineId}, Name: {DisplayName}, User: {User}.", id, request?.DisplayName, this.User?.Identity?.Name);
                    var state = await workspaceService.CreateAsync(id, request!, cancellationToken);
                    var created = state.Workspaces.Single(w => string.Equals(w.DisplayName, request!.DisplayName.Trim(), StringComparison.OrdinalIgnoreCase));
                    return this.CreatedAtRoute("GetWorkspace.V1", new { id, workspace = created.Id, version = ApiVersions.V1RouteValue }, await workspaceService.DescribePipelineAsync(state, cancellationToken));
                }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
                catch (WorkspaceConflictException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status409Conflict); }
            }

            /// <summary>Lists workspaces and their current owners.</summary>
            [HttpGet("{id}/workspaces")]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<IReadOnlyList<WorkspaceResponse>>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            public async Task<ActionResult<IReadOnlyList<WorkspaceResponse>>> GetWorkspaces(string id, CancellationToken cancellationToken) {
                try {
                    var pipeline = await workspaceService.GetPipelineAsync(id, cancellationToken);
                    return this.Ok(await workspaceService.DescribeWorkspacesAsync(pipeline.Workspaces.Select(workspace => (id, workspace)).ToArray(), cancellationToken));
                }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
                catch (WorkspaceConflictException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status409Conflict); }
            }

            /// <summary>Reads a bounded page of Workspace geometries with current, Pipeline-bound Package memberships. Set includeAoi=false to omit Package AOIs.</summary>
            [HttpGet("{id}/workspaces/overview")]
            [TypeFilter(typeof(WorkspacePackagesResultTimingFilter))]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<PagedResponse<WorkspaceOverviewResponse>>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            public async Task<ActionResult<PagedResponse<WorkspaceOverviewResponse>>> GetWorkspaceOverview(
                string id, CancellationToken cancellationToken,
                [FromQuery, Range(1, int.MaxValue)] int page = 1,
                [FromQuery, Range(1, 20)] int pageSize = DefaultPageSize, [FromQuery] bool includeAoi = true) {
                try { return this.Ok(await workspaceService.GetOverviewAsync(id, page, pageSize, cancellationToken, includeAoi)); }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
            }

            /// <summary>Gets a workspace and its Esri JSON polygon.</summary>
            [HttpGet("{id}/workspaces/{workspace}", Name = "GetWorkspace.V1")]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<WorkspaceDetailResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            public async Task<ActionResult<WorkspaceDetailResponse>> GetWorkspace(string id, string workspace, CancellationToken cancellationToken) {
                try {
                    var result = await workspaceService.GetWorkspaceAsync(id, workspace, cancellationToken);
                    return this.Ok(result);
                }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
                catch (WorkspaceConflictException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status409Conflict); }
            }

            /// <summary>Lists bound packages intersecting this workspace. Set includeAoi=false to omit Package AOIs.</summary>
            [HttpGet("{id}/workspaces/{workspace}/packages")]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [TypeFilter(typeof(WorkspacePackagesResultTimingFilter))]
            [ProducesResponseType<PagedResponse<WorkspacePackageResponse>>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            public async Task<ActionResult<PagedResponse<WorkspacePackageResponse>>> GetWorkspacePackages(string id, string workspace, CancellationToken cancellationToken, [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, PackageRepository.MaximumPageSize)] int pageSize = DefaultPageSize, [FromQuery] bool includeAoi = true) {
                try {
                    var result = await workspaceService.GetPackagesAsync(id, workspace, page, pageSize, cancellationToken, includeAoi);
                    return this.Ok(result);
                }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
                catch (WorkspaceConflictException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status409Conflict); }
            }

            /// <summary>Sets the contextual Compilation status of a current Workspace member.</summary>
            [HttpPut("{id}/workspaces/{workspace}/packages/{packageId}/status")]
            [Consumes("application/json")]
            [RequestSizeLimit(4 * 1024)]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<JobStatusMutationResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType(StatusCodes.Status401Unauthorized)]
            [ProducesResponseType(StatusCodes.Status403Forbidden)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
            public Task<ActionResult<JobStatusMutationResponse>> SetJobStatus(
                string id, string workspace, string packageId, [FromBody] JobStatusRequest request, CancellationToken cancellationToken) =>
                this.MutateJob(id, workspace, packageId,
                    actor => workspaceService.SetJobStatusAsync(id, workspace, packageId, request, actor, cancellationToken));

            /// <summary>Reviews the current Compilation outcome of a current Workspace member.</summary>
            [HttpPost("{id}/workspaces/{workspace}/packages/{packageId}/qc")]
            [Consumes("application/json")]
            [RequestSizeLimit(32 * 1024)]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None, Order = int.MinValue)]
            [ProducesResponseType<JobStatusMutationResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType(StatusCodes.Status401Unauthorized)]
            [ProducesResponseType(StatusCodes.Status403Forbidden)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
            [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
            public Task<ActionResult<JobStatusMutationResponse>> SetJobQc(
                string id, string workspace, string packageId, [FromBody] JobQcRequest request, CancellationToken cancellationToken) =>
                this.MutateJob(id, workspace, packageId,
                    actor => workspaceService.SetJobQcAsync(id, workspace, packageId, request, actor, cancellationToken),
                    isQc: true);

            private async Task<ActionResult<JobStatusMutationResponse>> MutateJob(
                string id, string workspace, string packageId, Func<string, Task<JobStatusMutationResponse>> update, bool isQc = false) {
                this.Response.Headers.CacheControl = "no-store";
                if (PackageHistoryActor.FromPrincipal(this.User) is not { } actor) { return this.Forbid(); }
                try {
                    return this.Ok(await update(actor));
                }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (JobStatusConflictException exception) {
                    return this.JobConflict(exception.Message, exception.Reason);
                }
                catch (JobQcTransitionException exception) {
                    return this.JobConflict(exception.Message, "jobQcTransitionConflict");
                }
                catch (Exception exception) when (exception is not OperationCanceledException) {
                    // QC can carry caller text. Log only the failure type and context for that path.
                    if (isQc) {
                        logger.LogError("Could not set Job QC. Failure: {FailureType}, PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}, PackageId: {PackageId}.",
                            exception.GetType().Name, id, workspace, packageId);
                    }
                    else {
                        logger.LogError(exception, "Could not set Job status. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}, PackageId: {PackageId}.",
                            id, workspace, packageId);
                    }
                    return this.Problem(title: isQc
                        ? "Could not set Job QC. Refresh Workspace membership to confirm the current status."
                        : "Could not set Job status. Refresh Workspace membership to confirm the current status.",
                        statusCode: StatusCodes.Status500InternalServerError);
                }
            }

            private ConflictObjectResult JobConflict(string title, string reason) {
                var problem = new ProblemDetails { Title = title, Status = StatusCodes.Status409Conflict };
                problem.Extensions["reason"] = reason;
                return this.Conflict(problem);
            }

            /// <summary>Claims the Workspace for the authenticated caller, optionally checking the observed owner.</summary>
            [HttpPost(WorkspaceLockRoute)]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<PipelineResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
            public async Task<ActionResult<PipelineResponse>> LockWorkspace(string id, string workspace, CancellationToken cancellationToken,
                [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? request = null) {
                if (this.GetWorkspaceAccount() is not { } caller) { return this.InvalidWorkspaceAccount(); }
                // MVC permits an omitted body. An explicit JSON null is not a request object.
                if (request is null && (this.Request.ContentLength is > 0 ||
                    this.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)) {
                    return this.Problem(title: "Supply a JSON object with an optional expectedOwner.", statusCode: StatusCodes.Status400BadRequest);
                }
                return await this.UpdateWorkspaceLock(id, workspace, caller, true, request.GetValueOrDefault(), cancellationToken);
            }

            /// <summary>Releases the Workspace when the authenticated caller owns it.</summary>
            [HttpDelete(WorkspaceLockRoute)]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<PipelineResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
            public async Task<ActionResult<PipelineResponse>> UnlockWorkspace(string id, string workspace, CancellationToken cancellationToken) {
                if (this.GetWorkspaceAccount() is not { } caller) { return this.InvalidWorkspaceAccount(); }
                return await this.UpdateWorkspaceLock(id, workspace, caller, false, default, cancellationToken);
            }

            private async Task<ActionResult<PipelineResponse>> UpdateWorkspaceLock(string id, string workspace, string caller, bool claim, JsonElement request, CancellationToken cancellationToken) {
                try {
                    var expectation = WorkspaceLockExpectation.Parse(request);
                    return this.Ok(await workspaceService.SetLockAsync(id, workspace, caller, claim, expectation, cancellationToken));
                }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
                catch (WorkspaceConflictException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status409Conflict); }
            }

            /// <summary>Reads only the current Workspace lock and whether it belongs to the caller.</summary>
            [HttpGet(WorkspaceLockRoute)]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<WorkspaceLockResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            public async Task<ActionResult<WorkspaceLockResponse>> GetWorkspaceLock(string id, string workspace, CancellationToken cancellationToken) {
                if (this.GetWorkspaceAccount() is not { } caller) { return this.InvalidWorkspaceAccount(); }
                try { return this.Ok(await workspaceService.GetLockAsync(id, workspace, caller, cancellationToken)); }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
            }

            /// <summary>Optionally resolves the current owner's profile. Actor is the stored B-number.</summary>
            [HttpGet(WorkspaceLockRoute + "/profile")]
            [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
            [ProducesResponseType<ActorProfileResponse>(StatusCodes.Status200OK)]
            [ProducesResponseType(StatusCodes.Status204NoContent)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
            [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
            public async Task<ActionResult<ActorProfileResponse>> GetWorkspaceLockProfile(string id, string workspace,
                [FromServices] ActorProfileService profiles, CancellationToken cancellationToken) {
                if (this.GetWorkspaceAccount() is not { } caller) { return this.InvalidWorkspaceAccount(); }
                try {
                    var current = await workspaceService.GetLockAsync(id, workspace, caller, cancellationToken);
                    if (current.Owner is not { } owner) { return this.NoContent(); }
                    var profile = await profiles.GetAsync(WorkspaceAccount.Qualify(owner), cancellationToken);
                    return profile is null ? this.NoContent() : this.Ok(profile with { Actor = owner });
                }
                catch (KeyNotFoundException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status404NotFound); }
                catch (InvalidDataException exception) { return this.Problem(title: exception.Message, statusCode: StatusCodes.Status400BadRequest); }
            }

            private string? GetWorkspaceAccount() => this.User.Identity is { IsAuthenticated: true } identity
                ? WorkspaceAccount.FromPrincipalName(identity.Name) : null;

            private ObjectResult InvalidWorkspaceAccount() =>
                this.Problem(title: "A signed-in Workspace account is required.", statusCode: StatusCodes.Status401Unauthorized);

            private const string _alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";

            private static string CreateStreamId() => Nanoid.Generate(_alphabet, 18);
        }
    }

}
