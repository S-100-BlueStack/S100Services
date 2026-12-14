using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using Eventuous;
using System.Text.Json;
using System.Diagnostics;

namespace DataCatalague.Api.Services;

/// <summary>Coordinates pipeline workspace events and geometry operations on the ArcGIS thread.</summary>
public sealed class WorkspaceService(InMemoryEventStore eventStore, StreamNameMap streams, ICommandService<PipelineState> commands, DispatchRepository coverage, PackageRepository packages, ArcGisDispatcher dispatcher, WorkspacePackageReadBatcher readBatcher, ILogger<WorkspaceService> logger)
{
    // The current host has one in-memory event store. Eventuous still checks stream
    // versions; this gate also prevents two local requests allocating duplicate coverage.
    private static readonly SemaphoreSlim MutationGate = new(1, 1);

    /// <summary>Loads the current pipeline directly, including writes not yet projected by the subscription.</summary>
    public async Task<PipelineState> GetPipelineAsync(string pipelineId, CancellationToken cancellationToken) {
        if (!await eventStore.StreamExists(streams.GetStreamName(new PipelineId(pipelineId)), cancellationToken)) { throw new KeyNotFoundException("Pipeline not found."); }
        var stream = await eventStore.LoadState<PipelineState, PipelineId>(streams, new(pipelineId), true, cancellationToken);
        return stream.State;
    }

    /// <summary>Creates validated workspace geometry, then records its reference in the pipeline.</summary>
    public async Task<PipelineState> CreateAsync(string pipelineId, AddWorkspaceRequest request, CancellationToken cancellationToken) {
        if (request is null || string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 200 || string.IsNullOrWhiteSpace(request.EsriJSON) || request.EsriJSON.Length > 1_000_000
            || request.DisplayScale is null || request.DisplayScale.maximumDisplayScale <= 0 || request.DisplayScale.minimumDisplayScale < request.DisplayScale.maximumDisplayScale) {
            throw new InvalidDataException("Supply a workspace name (up to 200 characters), polygon Esri JSON (up to 1 MB) and a valid display-scale range.");
        }
        await MutationGate.WaitAsync(cancellationToken);
        try {
            var pipeline = await GetPipelineAsync(pipelineId, cancellationToken);
            var name = request.DisplayName.Trim();
            if (pipeline.Workspaces.Any(w => string.Equals(w.DisplayName, name, StringComparison.OrdinalIgnoreCase))) { throw new WorkspaceConflictException("A workspace with this name already exists in the pipeline."); }
            var reference = await dispatcher.ExecuteAsync(() => {
                try {
                    var polygon = ParsePolygon(request.EsriJSON);
                    return coverage.AddWorkspaceAOI(polygon, pipelineId, name, cancellationToken);
                }
                catch (Exception exception) when (exception is ArcGIS.Core.Geometry.Exceptions.GeometryException or ArgumentException) {
                    throw new InvalidDataException("Workspace polygon cannot be projected or stored in the coverage spatial reference.", exception);
                }
            });
            try {
                // Finish recording committed coverage even if the caller disconnects.
                var result = await commands.Handle(new PipelineCommands.CreateWorkspace(pipelineId, name, request.DisplayScale, reference), CancellationToken.None);
                if (!result.Success) { throw new WorkspaceConflictException("Pipeline changed while creating the workspace; retry the request."); }
                logger.LogInformation("Created workspace. PipelineId: {PipelineId}, WorkspaceGeometry: {GeometryRef}.", pipelineId, reference);
                return result.Get()!.State;
            }
            catch (Exception exception) {
                // An event-store failure may be ambiguous. Delete only after confirming
                // that the current stream does not reference the newly written coverage.
                try {
                    var current = await GetPipelineAsync(pipelineId, CancellationToken.None);
                    if (!current.Workspaces.Any(w => w.GeometryRef == reference)) {
                        await dispatcher.ExecuteAsync(() => { coverage.DeleteWorkspaceGeometry(reference); return true; });
                    }
                }
                catch (Exception cleanupException) {
                    logger.LogError(cleanupException, "Could not verify or clean up workspace coverage after event failure. PipelineId: {PipelineId}, GeometryRef: {GeometryRef}.", pipelineId, reference);
                }
                logger.LogError(exception, "Could not record workspace creation. PipelineId: {PipelineId}, GeometryRef: {GeometryRef}.", pipelineId, reference);
                throw;
            }
        }
        finally { MutationGate.Release(); }
    }

    /// <summary>Reads the current owner without loading geometry or Package membership.</summary>
    internal async Task<WorkspaceLockResponse> GetLockAsync(string pipelineId, string workspaceId, string caller, CancellationToken cancellationToken) {
        var workspace = FindWorkspace(await GetPipelineAsync(pipelineId, cancellationToken), workspaceId);
        var owners = await dispatcher.ExecuteAsync(() => coverage.ReadWorkspaceOwners([(pipelineId, workspace.GeometryRef)], cancellationToken));
        return new(pipelineId, workspace.Id, owners[0], owners[0] == caller);
    }

    /// <summary>Claims or releases a Workspace in one serialized geodatabase transaction.</summary>
    internal async Task<PipelineResponse> SetLockAsync(string pipelineId, string workspaceId, string caller, bool claim,
        WorkspaceLockExpectation expectation, CancellationToken cancellationToken) {
        var pipeline = await GetPipelineAsync(pipelineId, cancellationToken);
        var workspace = FindWorkspace(pipeline, workspaceId);
        var owners = await dispatcher.ExecuteAsync(() =>
            coverage.SetWorkspaceOwner(pipelineId, pipeline.Workspaces, workspace, caller, claim, expectation, cancellationToken));
        return MapPipeline(pipeline, pipeline.Workspaces.Select((item, index) => WorkspaceResponse.FromState(item, owners[index])).ToArray());
    }

    internal async Task<IReadOnlyList<PipelineResponse>> DescribePipelinesAsync(
        IReadOnlyList<PipelineState> pipelines, CancellationToken cancellationToken) {
        var responses = await DescribeWorkspacesAsync(pipelines.SelectMany(pipeline =>
            pipeline.Workspaces.Select(workspace => (pipeline.Id!.Value, workspace))).ToArray(), cancellationToken);
        var pipelineResponses = new PipelineResponse[pipelines.Count];
        var offset = 0;
        for (var index = 0; index < pipelines.Count; index++) {
            var pipeline = pipelines[index];
            var end = offset + pipeline.Workspaces.Length;
            pipelineResponses[index] = MapPipeline(pipeline, responses[offset..end]);
            offset = end;
        }
        return pipelineResponses;
    }

    internal async Task<PipelineResponse> DescribePipelineAsync(PipelineState state, CancellationToken cancellationToken) =>
        (await DescribePipelinesAsync([state], cancellationToken))[0];

    internal async Task<WorkspaceResponse[]> DescribeWorkspacesAsync(
        IReadOnlyList<(string PipelineId, Workspace Workspace)> workspaces, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (workspaces.Count == 0) { return []; }
        var references = workspaces.Select(item => (item.PipelineId, item.Workspace.GeometryRef)).ToArray();
        var owners = await dispatcher.ExecuteAsync(() => coverage.ReadWorkspaceOwners(references, cancellationToken));
        return workspaces.Select((item, index) => WorkspaceResponse.FromState(item.Workspace, owners[index])).ToArray();
    }

    private static PipelineResponse MapPipeline(PipelineState state, IReadOnlyList<WorkspaceResponse> workspaces) => new() {
        Id = state.Id!,
        DisplayName = state.DisplayName,
        Description = state.Description,
        LastUpdatedUtc = state.LastUpdatedUtc,
        Workspaces = workspaces,
    };

    /// <summary>Returns workspaces whose geometry intersects the package stored AOI in this pipeline.</summary>
    public async Task<IReadOnlyList<WorkspaceResponse>> GetIntersectionsAsync(string packageId, string pipelineId, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        var total = Stopwatch.StartNew();
        var eventStateMs = 0.0;
        var queueWaitMs = 0.0;
        var geometryReadMs = 0.0;
        var intersectionMs = 0.0;
        var workspaceCount = 0;
        var matchCount = 0;
        var outcome = "Failed";
        try {
            var pipeline = await GetPipelineAsync(pipelineId, cancellationToken);
            if (!await eventStore.StreamExists(streams.GetStreamName(new PackageId(packageId)), cancellationToken)) { throw new KeyNotFoundException("Package not found."); }
            var package = await eventStore.LoadState<PackageState, PackageId>(streams, new(packageId), true, cancellationToken);
            eventStateMs = total.Elapsed.TotalMilliseconds;
            var workspaces = pipeline.Workspaces;
            workspaceCount = workspaces.Count();
            var reads = workspaces.Select(workspace => new WorkspaceGeometryRead(workspace.GeometryRef, cancellationToken, pipelineId)).ToArray();
            var queuedAt = Stopwatch.GetTimestamp();
            var matches = await dispatcher.ExecuteAsync<IReadOnlyList<WorkspaceResponse>>(() => {
                queueWaitMs = Stopwatch.GetElapsedTime(queuedAt).TotalMilliseconds;
                cancellationToken.ThrowIfCancellationRequested();
                var geometryTimer = Stopwatch.StartNew();
                IReadOnlyList<Polygon> geometries;
                IReadOnlyList<WorkspaceGeometryReadResult> rows;
                try {
                    rows = coverage.ReadWorkspaceGeometryBatch(reads, out _);
                    geometries = rows.Select(row => row.Error is { } error
                        ? throw error : row.Geometry!).ToArray();
                }
                finally { geometryReadMs = geometryTimer.Elapsed.TotalMilliseconds; }
                var intersectionTimer = Stopwatch.StartNew();
                IReadOnlyList<bool> intersections;
                try {
                    intersections = geometries.Count == 0
                        ? Array.Empty<bool>()
                        : packages.AoiIntersectsWorkspaces(package.State.GeometryRef ?? throw new InvalidOperationException("Package has no rectangular AOI reference."), geometries, cancellationToken);
                }
                finally { intersectionMs = intersectionTimer.Elapsed.TotalMilliseconds; }
                var result = new List<WorkspaceResponse>();
                for (var index = 0; index < workspaces.Length; index++) {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!intersections[index]) { continue; }
                    var row = rows[index];
                    if (row.OwnerError is { } error) { throw error; }
                    result.Add(WorkspaceResponse.FromState(workspaces[index], row.Owner));
                }
                return result;
            });
            matchCount = matches.Count;
            outcome = "Succeeded";
            return matches;
        }
        catch (OperationCanceledException) {
            outcome = "Canceled";
            throw;
        }
        finally {
            if (eventStateMs == 0) { eventStateMs = total.Elapsed.TotalMilliseconds; }
            logger.LogInformation(
                "Workspace intersection read {Outcome}. PipelineId: {PipelineId}, Workspaces: {WorkspaceCount}, Matches: {MatchCount}, EventStateMs: {EventStateMs}, ArcGisQueueWaitMs: {ArcGisQueueWaitMs}, WorkspaceGeometryMs: {WorkspaceGeometryMs}, AoiIntersectionMs: {AoiIntersectionMs}, TotalMs: {TotalMs}.",
                outcome, pipelineId, workspaceCount, matchCount, eventStateMs, queueWaitMs, geometryReadMs, intersectionMs, total.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>Evaluates prospective Workspace matches without reading or changing bindings.</summary>
    internal async Task<BindingPreviewResponse> GetBindingPreviewAsync(string packageId, string pipelineId, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        var total = Stopwatch.StartNew();
        var outcome = "Failed";
        var workspaceCount = 0;
        var matchCount = 0;
        var eventStateMs = 0.0;
        var queueWaitMs = 0.0;
        var nativeMs = 0.0;
        try {
            PipelineState pipeline;
            PackageState package;
            // Only missing event state is a 404. Native lookup failures, including
            // missing coverage for an existing entity, must fail the whole preview.
            try {
                if (!await eventStore.StreamExists(streams.GetStreamName(new PipelineId(pipelineId)), cancellationToken)) {
                    throw new BindingPreviewNotFoundException("Pipeline not found.");
                }
                pipeline = (await eventStore.LoadState<PipelineState, PipelineId>(streams, new(pipelineId), true, cancellationToken)).State;
            }
            catch (StreamNotFound) { throw new BindingPreviewNotFoundException("Pipeline not found."); }
            try {
                if (!await eventStore.StreamExists(streams.GetStreamName(new PackageId(packageId)), cancellationToken)) {
                    throw new BindingPreviewNotFoundException("Package not found.");
                }
                package = (await eventStore.LoadState<PackageState, PackageId>(streams, new(packageId), true, cancellationToken)).State;
            }
            catch (StreamNotFound) { throw new BindingPreviewNotFoundException("Package not found."); }
            cancellationToken.ThrowIfCancellationRequested();
            eventStateMs = total.Elapsed.TotalMilliseconds;
            if (pipeline.Id?.Value != pipelineId || package.Id?.Value != packageId) {
                throw new InvalidOperationException("Assignment preview state identity mismatch.");
            }
            if (package.IsDiscarded) { throw new PipelineAssignmentConflictException("Reopen the Package before assigning a Workstream."); }

            var workspaces = pipeline.Workspaces;
            workspaceCount = workspaces.Length;
            var reads = workspaces.Select(workspace => new WorkspaceGeometryRead(workspace.GeometryRef, cancellationToken, pipelineId)).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            var queuedAt = Stopwatch.GetTimestamp();
            var preview = await dispatcher.ExecuteAsync(() => {
                queueWaitMs = Stopwatch.GetElapsedTime(queuedAt).TotalMilliseconds;
                cancellationToken.ThrowIfCancellationRequested();
                var native = Stopwatch.StartNew();
                try {
                    // Read every registered coverage row once. Even a nonmatching
                    // row must be valid and in scope for the snapshot to be complete.
                    var rows = coverage.ReadWorkspaceGeometryBatch(reads, out _);
                    var geometries = new Polygon[workspaces.Length];
                    for (var index = 0; index < workspaces.Length; index++) {
                        cancellationToken.ThrowIfCancellationRequested();
                        var row = rows[index];
                        if (row.Error is { } geometryError) { throw geometryError; }
                        if (row.OwnerError is { } scopeError) { throw scopeError; }
                        geometries[index] = PackageRepository.RequireUsablePreviewPolygon(row.Geometry);
                    }
                    var evaluated = packages.EvaluatePreviewIntersections(package.GeometryRef, geometries, cancellationToken);
                    var aoi = SerializePreviewPolygon(evaluated.Aoi);
                    var matches = new List<BindingPreviewWorkspaceResponse>();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (var index = 0; index < workspaces.Length; index++) {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!evaluated.Intersections[index]) { continue; }
                        var workspace = workspaces[index];
                        if (seen.Add(workspace.Id)) {
                            matches.Add(new(workspace.Id, workspace.DisplayName, SerializePreviewPolygon(geometries[index])));
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    return new BindingPreviewResponse(packageId, pipelineId, aoi, matches);
                }
                finally { nativeMs = native.Elapsed.TotalMilliseconds; }
            });
            cancellationToken.ThrowIfCancellationRequested();
            matchCount = preview.Workspaces.Count;
            outcome = "Succeeded";
            return preview;
        }
        catch (OperationCanceledException) {
            outcome = "Canceled";
            throw;
        }
        finally {
            logger.LogInformation(
                "Assignment preview read {Outcome}. PipelineId: {PipelineId}, Workspaces: {WorkspaceCount}, Matches: {MatchCount}, EventStateMs: {EventStateMs}, ArcGisQueueWaitMs: {ArcGisQueueWaitMs}, NativeMs: {NativeMs}, TotalMs: {TotalMs}.",
                outcome, pipelineId, workspaceCount, matchCount, eventStateMs, queueWaitMs, nativeMs, total.Elapsed.TotalMilliseconds);
        }
    }

    private static JsonElement SerializePreviewPolygon(Polygon polygon) {
        var json = JsonSerializer.Deserialize<JsonElement>(polygon.ToJson());
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("spatialReference", out var spatialReference)
            || spatialReference.ValueKind != JsonValueKind.Object
            || (!json.TryGetProperty("rings", out _) && !json.TryGetProperty("curveRings", out _))) {
            throw new InvalidOperationException("Could not serialize assignment preview coverage.");
        }
        return json;
    }

    /// <summary>Returns a workspace with its complete polygon in Esri JSON.</summary>
    public async Task<WorkspaceDetailResponse> GetWorkspaceAsync(string pipelineId, string workspaceId, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        var total = Stopwatch.StartNew();
        var eventStateMs = 0.0;
        var batchSize = 0;
        var batchWaitMs = 0.0;
        var queueWaitMs = 0.0;
        var workspaceScopeMs = 0.0;
        var workspaceGeometryMs = 0.0;
        var serializationMs = 0.0;
        var outcome = "Failed";
        try {
            // Preserve event-state validation before an ArcGIS request is admitted.
            var workspace = FindWorkspace(await GetPipelineAsync(pipelineId, cancellationToken), workspaceId);
            eventStateMs = total.Elapsed.TotalMilliseconds;
            var geometry = await readBatcher.ReadGeometryAsync(pipelineId, workspace.GeometryRef, cancellationToken);
            batchSize = geometry.BatchSize;
            batchWaitMs = geometry.BatchWaitMs;
            queueWaitMs = geometry.ArcGisQueueWaitMs;
            workspaceScopeMs = geometry.WorkspaceScopeMs;
            workspaceGeometryMs = geometry.WorkspaceGeometryMs;
            serializationMs = geometry.SerializationMs;
            cancellationToken.ThrowIfCancellationRequested();
            outcome = "Succeeded";
            return new(WorkspaceResponse.FromState(workspace, geometry.Owner), geometry.EsriJson);
        }
        catch (OperationCanceledException) {
            outcome = "Canceled";
            throw;
        }
        finally {
            logger.LogInformation(
                "Workspace detail read {Outcome}. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}, BatchSize: {BatchSize}, EventStateMs: {EventStateMs}, BatchWaitMs: {BatchWaitMs}, ArcGisQueueWaitMs: {ArcGisQueueWaitMs}, WorkspaceScopeMs: {WorkspaceScopeMs}, WorkspaceGeometryMs: {WorkspaceGeometryMs}, SerializationMs: {SerializationMs}, TotalMs: {TotalMs}.",
                outcome, pipelineId, workspaceId, batchSize, eventStateMs, batchWaitMs, queueWaitMs, workspaceScopeMs, workspaceGeometryMs, serializationMs, total.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>Returns a page of bound packages whose current stored AOIs intersect this workspace.</summary>
    public async Task<PagedResponse<WorkspacePackageResponse>> GetPackagesAsync(string pipelineId, string workspaceId, int page, int pageSize, CancellationToken cancellationToken, bool includeAoi = true) {
        if (page < 1 || pageSize is < 1 or > PackageRepository.MaximumPageSize) { throw new InvalidDataException("Page must be positive and pageSize must be from 1 to 200."); }
        cancellationToken.ThrowIfCancellationRequested();
        var total = Stopwatch.StartNew();
        var eventStateMs = 0.0;
        var queueWaitMs = 0.0;
        var batchWaitMs = 0.0;
        var batchSize = 0;
        var workspaceScopeMs = 0.0;
        var packageScopeMs = 0.0;
        var workspaceGeometryMs = 0.0;
        var spatialQueryMs = 0.0;
        var packageHydrationMs = 0.0;
        var responseBuildMs = 0.0;
        int? spatialQueryCount = null;
        int? aoiHydrationAttempts = null;
        var matchCount = 0;
        var returnedCount = 0;
        var outcome = "Failed";
        try {
            var workspace = FindWorkspace(await GetPipelineAsync(pipelineId, cancellationToken), workspaceId);
            eventStateMs = total.Elapsed.TotalMilliseconds;
            var pageData = await readBatcher.ReadAsync(pipelineId, workspace.GeometryRef, page, pageSize, cancellationToken, includeAoi);
            batchSize = pageData.BatchSize;
            batchWaitMs = pageData.BatchWaitMs;
            queueWaitMs = pageData.ArcGisQueueWaitMs;
            workspaceScopeMs = pageData.WorkspaceScopeMs;
            workspaceGeometryMs = pageData.WorkspaceGeometryMs;
            packageScopeMs = pageData.PackageScopeMs;
            spatialQueryMs = pageData.SpatialQueryMs;
            packageHydrationMs = pageData.PackageHydrationMs;
            spatialQueryCount = pageData.SpatialQueryCount;
            aoiHydrationAttempts = pageData.AoiHydrationAttempts;
            matchCount = pageData.TotalCount;
            var responseTimer = Stopwatch.StartNew();
            IReadOnlyList<WorkspacePackageResponse> items;
            try {
                items = BuildPackageRows(pipelineId, workspace.Id, pageData.Items, cancellationToken);
            }
            finally { responseBuildMs = responseTimer.Elapsed.TotalMilliseconds; }
            cancellationToken.ThrowIfCancellationRequested();
            returnedCount = items.Count;
            outcome = "Succeeded";
            return new PagedResponse<WorkspacePackageResponse> { Items = items, Page = page, PageSize = pageSize, TotalCount = matchCount };
        }
        catch (OperationCanceledException) {
            outcome = "Canceled";
            throw;
        }
        finally {
            logger.LogInformation(
                "Workspace packages read {Outcome}. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}, Page: {Page}, PageSize: {PageSize}, Matches: {MatchCount}, Returned: {ReturnedCount}, IncludeAoi: {IncludeAoi}, SpatialQueryCount: {SpatialQueryCount}, AoiHydrationAttempts: {AoiHydrationAttempts}, BatchSize: {BatchSize}, EventStateMs: {EventStateMs}, BatchWaitMs: {BatchWaitMs}, ArcGisQueueWaitMs: {ArcGisQueueWaitMs}, WorkspaceScopeMs: {WorkspaceScopeMs}, WorkspaceGeometryMs: {WorkspaceGeometryMs}, PackageScopeMs: {PackageScopeMs}, SpatialQueryMs: {SpatialQueryMs}, PackageHydrationMs: {PackageHydrationMs}, ResponseBuildMs: {ResponseBuildMs}, TotalMs: {TotalMs}.",
                outcome, pipelineId, workspaceId, page, pageSize, matchCount, returnedCount, includeAoi, spatialQueryCount, aoiHydrationAttempts, batchSize, eventStateMs, batchWaitMs, queueWaitMs, workspaceScopeMs, workspaceGeometryMs, packageScopeMs, spatialQueryMs, packageHydrationMs, responseBuildMs, total.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>Loads a bounded page of Workspace polygons and Pipeline-scoped Package membership in one ArcGIS action.</summary>
    public async Task<PagedResponse<WorkspaceOverviewResponse>> GetOverviewAsync(
        string pipelineId, int page, int pageSize, CancellationToken cancellationToken, bool includeAoi = true) {
        if (page < 1 || pageSize is < 1 or > 20) {
            throw new InvalidDataException("Page must be positive and pageSize must be from 1 to 20.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var total = Stopwatch.StartNew();
        var pipeline = await this.GetPipelineAsync(pipelineId, cancellationToken);
        var eventStateMs = total.Elapsed.TotalMilliseconds;
        var allWorkspaces = pipeline.Workspaces;
        var offset = ((long)page - 1) * pageSize;
        var selected = offset >= allWorkspaces.Length
            ? Array.Empty<Workspace>()
            : allWorkspaces.Skip((int)offset).Take(pageSize).ToArray();
        var spatialQueryCount = 0;
        var aoiHydrationAttempts = 0;
        var spatialQueryMs = 0.0;
        var packageHydrationMs = 0.0;
        var responseBuildMs = 0.0;

        var queueWaitMs = 0.0;
        var workspaceScopeMs = 0.0;
        var packageScopeMs = 0.0;
        var geometryFailures = 0;
        var packageFailures = 0;
        var queuedAt = Stopwatch.GetTimestamp();
        IReadOnlyList<WorkspaceOverviewResponse> items = selected.Length == 0 ? [] : await dispatcher.ExecuteAsync<IReadOnlyList<WorkspaceOverviewResponse>>(() => {
            queueWaitMs = Stopwatch.GetElapsedTime(queuedAt).TotalMilliseconds;
            cancellationToken.ThrowIfCancellationRequested();
            // Both datasets are opened once for this bounded page, not once per HTTP request.
            // ArcGIS polygons and geodatabase handles must never leave the STA thread.
            var geometryReads = selected.Select(workspace =>
                new WorkspaceGeometryRead(workspace.GeometryRef, cancellationToken, pipelineId)).ToArray();
            var geometries = coverage.ReadWorkspaceGeometryBatch(geometryReads, out workspaceScopeMs);
            cancellationToken.ThrowIfCancellationRequested();

            var queries = new List<WorkspacePackagePageQuery>();
            var queryIndices = new int[selected.Length];
            Array.Fill(queryIndices, -1);
            for (var index = 0; index < selected.Length; index++) {
                cancellationToken.ThrowIfCancellationRequested();
                if (geometries[index].Geometry is not { } polygon || geometries[index].Error is not null) {
                    geometryFailures++;
                    logger.LogWarning(geometries[index].Error,
                        "Workspace overview geometry unavailable. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}.",
                        pipelineId, selected[index].Id);
                    continue;
                }
                queryIndices[index] = queries.Count;
                // Keep the existing membership ordering, current-AOI filter and per-Workspace pagination.
                queries.Add(new WorkspacePackagePageQuery(pipelineId, polygon, 1, PackageRepository.MaximumPageSize, cancellationToken, includeAoi));
            }

            IReadOnlyList<WorkspacePackagePageReadResult> packagePages = [];
            Exception? packageScopeError = null;
            if (queries.Count > 0) {
                try { packagePages = packages.ReadWorkspacePackagePages(queries, out packageScopeMs); }
                catch (Exception exception) when (exception is not OperationCanceledException) {
                    packageScopeError = exception;
                    logger.LogWarning(exception, "Workspace overview Package scope unavailable. PipelineId: {PipelineId}.", pipelineId);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var nativePage in packagePages) {
                spatialQueryCount += nativePage.SpatialQueryCount;
                aoiHydrationAttempts += nativePage.AoiHydrationAttempts;
                spatialQueryMs += nativePage.SpatialQueryMs;
                packageHydrationMs += nativePage.PackageHydrationMs;
            }
            var buildStarted = Stopwatch.GetTimestamp();
            var results = new WorkspaceOverviewResponse[selected.Length];
            for (var index = 0; index < selected.Length; index++) {
                cancellationToken.ThrowIfCancellationRequested();
                string? json = null;
                PagedResponse<WorkspacePackageResponse>? pageData = null;
                var polygon = geometries[index].Geometry;
                if (polygon is not null && geometries[index].Error is null) {
                    try { json = polygon.ToJson(); }
                    catch (Exception exception) {
                        geometryFailures++;
                        logger.LogWarning(exception,
                            "Workspace overview serialization unavailable. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}.",
                            pipelineId, selected[index].Id);
                    }
                    var queryIndex = queryIndices[index];
                    if (queryIndex >= 0 && packageScopeError is null) {
                        var packagePage = packagePages[queryIndex];
                        if (packagePage.Error is null) {
                            try {
                                pageData = new PagedResponse<WorkspacePackageResponse> {
                                    Items = BuildPackageRows(pipelineId, selected[index].Id, packagePage.Items, cancellationToken),
                                    Page = 1,
                                    PageSize = PackageRepository.MaximumPageSize,
                                    TotalCount = packagePage.TotalCount,
                                };
                            }
                            catch (Exception exception) when (exception is not OperationCanceledException) {
                                logger.LogWarning(exception,
                                    "Workspace overview Package evidence unavailable. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}.",
                                    pipelineId, selected[index].Id);
                            }
                        }
                        else if (packagePage.Error is not OperationCanceledException) {
                            logger.LogWarning(packagePage.Error,
                                "Workspace overview Package membership unavailable. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}.",
                                pipelineId, selected[index].Id);
                        }
                    }
                    if (pageData is null) { packageFailures++; }
                }
                var workspace = selected[index];
                var ownerError = geometries[index].OwnerError;
                if (ownerError is not null) {
                    logger.LogWarning(ownerError, "Workspace overview ownership unavailable. PipelineId: {PipelineId}, WorkspaceId: {WorkspaceId}.", pipelineId, workspace.Id);
                }
                // A missing property is unknown. A present JSON null is a confirmed unlocked row.
                JsonElement? owner = geometries[index].Error is null && ownerError is null
                    ? JsonSerializer.SerializeToElement(geometries[index].Owner) : null;
                results[index] = new WorkspaceOverviewResponse(
                    new WorkspaceOverviewSummary(workspace.Id, workspace.DisplayName, workspace.DisplayScale, owner, null), json, pageData);
            }
            cancellationToken.ThrowIfCancellationRequested();
            responseBuildMs = Stopwatch.GetElapsedTime(buildStarted).TotalMilliseconds;
            return results;
        });

        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation(
            "Workspace overview read Succeeded. PipelineId: {PipelineId}, Page: {Page}, PageSize: {PageSize}, Workspaces: {WorkspaceCount}, GeometryFailures: {GeometryFailures}, PackageFailures: {PackageFailures}, IncludeAoi: {IncludeAoi}, Matches: {MatchCount}, Returned: {ReturnedCount}, SpatialQueryCount: {SpatialQueryCount}, AoiHydrationAttempts: {AoiHydrationAttempts}, SpatialQueryMs: {SpatialQueryMs}, PackageHydrationMs: {PackageHydrationMs}, ResponseBuildMs: {ResponseBuildMs}, EventStateMs: {EventStateMs}, ArcGisQueueWaitMs: {ArcGisQueueWaitMs}, WorkspaceScopeMs: {WorkspaceScopeMs}, PackageScopeMs: {PackageScopeMs}, TotalMs: {TotalMs}.",
            pipelineId, page, pageSize, items.Count, geometryFailures, packageFailures, includeAoi,
            items.Sum(item => item.Packages?.TotalCount ?? 0), items.Sum(item => item.Packages?.Items.Count ?? 0),
            spatialQueryCount, aoiHydrationAttempts, spatialQueryMs, packageHydrationMs, responseBuildMs,
            eventStateMs, queueWaitMs, workspaceScopeMs, packageScopeMs, total.Elapsed.TotalMilliseconds);
        return new PagedResponse<WorkspaceOverviewResponse> {
            Items = items, Page = page, PageSize = pageSize, TotalCount = allWorkspaces.Length,
        };
    }

    internal Task<JobStatusMutationResponse> SetJobStatusAsync(
        string pipelineId, string workspaceId, string packageId, JobStatusRequest request, string actor, CancellationToken token) {
        ValidateJobIdentifiers(pipelineId, workspaceId, packageId);
        if (!JobStatus.IsValid(request.Status) || !JobStatus.IsRevision(request.ExpectedRevision)) {
            throw new InvalidDataException("Supply status as open, done or noUpdate and a valid expectedRevision.");
        }

        return this.MutateJobAsync(pipelineId, workspaceId, packageId, token, (context, position) =>
            eventStore.ChangeJobStatus(context, request.Status!, request.ExpectedRevision!, actor, streams, token, position));
    }

    internal Task<JobStatusMutationResponse> SetJobQcAsync(
        string pipelineId, string workspaceId, string packageId, JobQcRequest request, string actor, CancellationToken token) {
        ValidateJobIdentifiers(pipelineId, workspaceId, packageId);
        if (!JobStatus.IsRevision(request.ExpectedRevision)) {
            throw new InvalidDataException("Supply a valid expectedRevision.");
        }
        var reason = JobQc.Validate(request.Action, request.Reason);
        return this.MutateJobAsync(pipelineId, workspaceId, packageId, token, (context, position) =>
            eventStore.ChangeJobQc(context, request.Action!, reason, request.ExpectedRevision!, actor, streams, token, position));
    }

    private static void ValidateJobIdentifiers(string pipelineId, string workspaceId, string packageId) {
        ValidateContextId(packageId);
        ValidateContextId(pipelineId);
        if (workspaceId.Length > 36 || !Guid.TryParseExact(workspaceId, "D", out _)) {
            throw new InvalidDataException("Supply a Workspace GUID.");
        }
    }

    private async Task<JobStatusMutationResponse> MutateJobAsync(
        string pipelineId, string workspaceId, string packageId, CancellationToken token,
        Func<JobContext, ulong, (JobStatusSnapshot Status, bool Changed)> commit) {
        // Assignment owns Bind/Unbind and Discard/Reopen. Geometry replacement owns
        // the current AOI. Wait for geometry first so a queued Job write does not
        // hold up assignment while an existing geometry edit completes.
        await PackageGeometryService.EditGate.WaitAsync(token);
        try {
            await PipelineAssignmentService.MutationGate.WaitAsync(token);
            try {
                var pipeline = await GetPipelineAsync(pipelineId, token);
                var workspace = FindWorkspace(pipeline, workspaceId);
                var id = new PackageId(packageId);
                if (!await eventStore.StreamExists(streams.GetStreamName(id), token)) { throw new KeyNotFoundException("Package not found."); }
                var package = (await eventStore.LoadState<PackageState, PackageId>(streams, id, true, token)).State;
                if (package.Id?.Value != packageId || pipeline.Id?.Value != pipelineId) {
                    throw new InvalidOperationException("Job context identity could not be verified.");
                }
                var context = new JobContext(packageId, pipelineId, workspace.Id);
                if (package.IsDiscarded || eventStore.GetJobBindingPosition(context, streams, token) is not { } bindingPosition) {
                    throw new JobStatusConflictException(membershipChanged: true);
                }

                // Reuse the native stored-AOI predicate and prove both shapes are usable.
                // Coverage scope is verified without reading the advisory lock owner.
                bool intersects;
                try {
                    intersects = await dispatcher.ExecuteAsync(() => {
                        var row = coverage.ReadWorkspaceGeometryBatch(
                            [new(workspace.GeometryRef, token, pipelineId, IncludeOwner: false)], out _)[0];
                        if (row.Error is { } geometryError) { throw geometryError; }
                        if (row.OwnerError is { } scopeError) { throw scopeError; }
                        var polygon = PackageRepository.RequireUsablePreviewPolygon(row.Geometry);
                        return packages.EvaluatePreviewIntersections(package.GeometryRef, [polygon], token).Intersections[0];
                    });
                }
                catch (Exception exception) when (exception is not OperationCanceledException) {
                    throw new InvalidOperationException("Current Job membership could not be verified.", exception);
                }
                token.ThrowIfCancellationRequested();
                if (!intersects) { throw new JobStatusConflictException(membershipChanged: true); }

                return JobStatusMutationResponse.FromResult(commit(context, bindingPosition));
            }
            finally { PipelineAssignmentService.MutationGate.Release(); }
        }
        finally { PackageGeometryService.EditGate.Release(); }
    }

    private IReadOnlyList<WorkspacePackageResponse> BuildPackageRows(
        string pipelineId, string workspaceId, IReadOnlyList<WorkspacePackageRow> rows, CancellationToken token) {
        var statuses = eventStore.ReadJobStatuses(pipelineId, workspaceId,
            rows.Select(row => new InMemoryEventStore.JobMembership(row.PackageId, row.BindingPosition)).ToArray(), streams, token);
        var result = new WorkspacePackageResponse[rows.Count];
        for (var index = 0; index < result.Length; index++) {
            token.ThrowIfCancellationRequested();
            var row = rows[index];
            // Undefined is reserved for deliberately unhydrated rows and omitted by the property serializer.
            var aoi = row.AoiJson is null ? default : JsonSerializer.Deserialize<JsonElement>(row.AoiJson);
            if (row.AoiJson is not null && aoi.ValueKind != JsonValueKind.Object) {
                throw new JsonException("Expected an Esri JSON object for the Package AOI.");
            }
            result[index] = new(row.PackageId, row.ShortId, aoi,
                JobStatusResponse.FromSnapshot(statuses[index]));
        }
        return result;
    }

    private static void ValidateContextId(string id) {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 200 || id != id.Trim() || id.Contains("::") || id.Any(char.IsControl)) {
            throw new InvalidDataException("Supply valid Package and Pipeline identifiers.");
        }
    }

    private static Workspace FindWorkspace(PipelineState pipeline, string workspaceId) {
        if (!Guid.TryParse(workspaceId, out var id)) { throw new InvalidDataException("Workspace ID must be a GUID."); }
        return pipeline.Workspaces.SingleOrDefault(w => w.Id == id.ToString("D")) ?? throw new KeyNotFoundException("Workspace not found in this pipeline.");
    }

    private static Polygon ParsePolygon(string json) {
        try {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("spatialReference", out var sr) || sr.ValueKind != JsonValueKind.Object
                || (!sr.TryGetProperty("wkid", out _) && !sr.TryGetProperty("wkt", out _))
                || (!root.TryGetProperty("rings", out _) && !root.TryGetProperty("curveRings", out _))) {
                throw new InvalidDataException("Supply an Esri JSON polygon with rings and a known spatialReference.");
            }
            var polygon = PolygonBuilderEx.FromJson(json);
            if (polygon.IsEmpty || polygon.SpatialReference is null || polygon.SpatialReference.IsUnknown || !double.IsFinite(polygon.Area) || polygon.Area == 0
                || polygon.Points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)) || !GeometryEngine.Instance.IsSimpleAsFeature(polygon)) {
                throw new InvalidDataException("Workspace geometry must be a nonempty, simple polygon with finite coordinates and a known spatial reference.");
            }
            return polygon;
        }
        catch (Exception exception) when (exception is JsonException or ArcGIS.Core.Geometry.Exceptions.GeometryException or ArgumentException) {
            throw new InvalidDataException("Invalid workspace Esri JSON polygon.", exception);
        }
    }
}

internal sealed class BindingPreviewNotFoundException(string message) : Exception(message);
