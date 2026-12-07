using ArcGIS.Core.Geometry;
using ArcGIS.Core.Geometry.Exceptions;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Commands;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Models;
using DataCatalague.Api.Repositories;
using Eventuous;
using System.Security.Cryptography;
using System.Text.Json;

namespace DataCatalague.Api.Services;

/// <summary>Resolves current package geometry and coordinates writes with the events that make their references current.</summary>
public sealed class PackageGeometryService(IEventStore eventStore, StreamNameMap streamNameMap, ICommandService<PackageState> commands, PackageRepository repository, ArcGisDispatcher dispatcher, ILogger<PackageGeometryService> logger)
{
    // The current API has one in-memory event store. Serialize replacement writes
    // across request scopes so retries cannot both allocate geometry rows.
    private static readonly SemaphoreSlim GeometryGate = new(1, 1);

    /// <summary>Reads the current AOI and all detailed coordinates directly from their stored references.</summary>
    /// <param name="id">The catalogue package identifier.</param>
    /// <param name="cancellationToken">Cancels the event read and work before or between geometry queries.</param>
    /// <returns>Esri JSON geometry objects, or null when the package does not exist.</returns>
    /// <exception cref="InvalidOperationException">The required AOI reference is absent, or a referenced geometry is invalid, missing or unusable.</exception>
    public async Task<PackageGeometryResponse?> GetAsync(string id, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await eventStore.StreamExists(streamNameMap.GetStreamName(new PackageId(id)), cancellationToken)) { return null; }
        var stream = await eventStore.LoadState<PackageState, PackageId>(streamNameMap, new(id), true, cancellationToken);

        // Replacements retain historical rows, so one captured state remains consistent
        // even if a new replacement commits while its geometries are being read.
        var geometry = await dispatcher.ExecuteAsync(() => repository.ReadPackageGeometry(stream.State, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return Map(geometry);
    }

    /// <summary>Filters and pages package states before reading their current geometry references.</summary>
    /// <param name="category">Optional exact category ID.</param>
    /// <param name="cancellationToken">Cancels filtering and geometry reads.</param>
    /// <param name="geometry">Optional Esri JSON envelope or polygon with a spatial reference.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Number of packages per page, bounded by the repository.</param>
    /// <param name="hasPipeline">Optional assignment status filter.</param>
    /// <param name="pipelineId">Optional exact pipeline ID.</param>
    /// <param name="includeDetails">Whether to hydrate points, curves and surfaces in addition to the AOI.</param>
    /// <returns>The matching geometry page and total count before pagination.</returns>
    public async Task<PagedResponse<PackageGeometryItemResponse>> GetPageAsync(string? category, CancellationToken cancellationToken, string? geometry = null, int page = 1, int pageSize = 20, bool? hasPipeline = null, string? pipelineId = null, bool includeDetails = false) {
        var selected = await repository.GetPackagesAsync(category, cancellationToken, geometry, page, pageSize, hasPipeline, pipelineId);
        // Keep the captured states, including their current references, throughout this
        // read. Concurrent replacements retain the rows those states still reference.
        var geometries = await dispatcher.ExecuteAsync(() => repository.ReadPackageGeometries(selected.Items, includeDetails, cancellationToken));
        var items = new List<PackageGeometryItemResponse>(selected.Items.Count);
        for (var index = 0; index < selected.Items.Count; index++) {
            cancellationToken.ThrowIfCancellationRequested();
            var state = selected.Items[index];
            var mapped = Map(geometries[index]);
            items.Add(new(state.Id!.Value, state.MetaData?.ShortId, mapped.Aoi, mapped.DetailedGeometry));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new() { Items = items, Page = page, PageSize = pageSize, TotalCount = selected.TotalCount };
    }

    internal static SemaphoreSlim EditGate => GeometryGate;

    internal static PackageGeometryResponse Map((string Aoi, IReadOnlyList<string> Points, string? Curves, string? Surfaces) geometry) {
        // Each group is independent: packages can contain all three simultaneously.
        var hasDetails = geometry.Points.Count > 0 || geometry.Curves is not null || geometry.Surfaces is not null;
        var details = !hasDetails ? null : new PackageDetailedGeometryResponse(geometry.Points.Select(json => JsonSerializer.Deserialize<JsonElement>(json)).ToArray(), ParseJson(geometry.Curves), ParseJson(geometry.Surfaces));
        return new(ParseJson(geometry.Aoi), details);

        static JsonElement? ParseJson(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
    }

    /// <summary>Replaces all detail groups and the AOI, or returns null when the package does not exist.</summary>
    /// <param name="id">The catalogue package identifier.</param>
    /// <param name="request">Esri JSON geometry groups; at least one detail group is required.</param>
    /// <param name="cancellationToken">Cancels validation and the geodatabase transaction before commit.</param>
    /// <returns>The updated package state, or null for an unknown identifier.</returns>
    /// <exception cref="InvalidDataException">The geometry request is invalid.</exception>
    /// <exception cref="InvalidOperationException">Geometry committed but the event could not be recorded.</exception>
    public async Task<PackageState?> ReplaceAsync(string id, AddPackageGeometryRequest request, CancellationToken cancellationToken, string? actor = null) {
        if (request is null || string.IsNullOrWhiteSpace(request.Aoi) || (request.Points is null && request.Curves is null && request.Surfaces is null)) {
            throw new InvalidDataException("Supply Aoi and at least one of Points, Curves or Surfaces as Esri JSON strings.");
        }

        await GeometryGate.WaitAsync(cancellationToken);
        try {
            // Check existence without throwing an expected StreamNotFound exception in the debugger.
            if (!await eventStore.StreamExists(streamNameMap.GetStreamName(new PackageId(id)), cancellationToken)) { return null; }
            var stream = await eventStore.LoadState<PackageState, PackageId>(streamNameMap, new(id), true, cancellationToken);

            // Persist the fingerprint in the event stream, rather than a request-scoped
            // cache, so a retry returns the committed references before allocating rows.
            var requestHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { request.Aoi, request.Points, request.Curves, request.Surfaces })));
            if (stream.State.GeometryRequestHash == requestHash) { return stream.State; }

            var absoluteUri = stream.State.AbsoluteUri?.AbsoluteUri ?? throw new InvalidOperationException($"Package '{id}' has no source URI.");
            var references = await dispatcher.ExecuteAsync(() => {
                cancellationToken.ThrowIfCancellationRequested();
                var geometry = Parse(request);
                return repository.AddPackageGeometries(geometry.Aoi, geometry.Points, geometry.Curves, geometry.Surfaces, SimplifiedAoiPolicy.CalculateFromDetails, id, absoluteUri, cancellationToken);
            });

            try {
                // These stores cannot share a transaction. Once ArcGIS commits, finish
                // recording the references even if the HTTP client has disconnected.
                var result = await commands.Handle(new PackagesCommands.ReplaceGeometry(id, references.Aoi, references.Details, requestHash, actor), CancellationToken.None);
                if (!result.Success) {
                    throw new InvalidOperationException($"Could not record geometry replacement for package '{id}'.");
                }
                logger.LogInformation("Replaced package geometry. PackageId: {PackageId}, Aoi: {Aoi}, Details: {@Details}.", id, references.Aoi, references.Details);
                return result.Get()!.State;
            }
            catch (Exception exception) {
                // Keep existing rows: old events still refer to them. Log newly committed
                // references so a failed event write can be diagnosed without losing data.
                logger.LogError(exception, "Geometry committed but package event persistence failed. PackageId: {PackageId}, Aoi: {Aoi}, Details: {@Details}", id, references.Aoi, references.Details);
                throw;
            }
        }
        finally {
            GeometryGate.Release();
        }
    }

    private static (Polygon Aoi, Multipoint? Points, Polyline? Curves, Polygon? Surfaces) Parse(AddPackageGeometryRequest request) {
        try {
            ValidateJson(request.Aoi, "Aoi", "rings", "curveRings");
            if (request.Points is not null) { ValidateJson(request.Points, "Points", "points"); }
            if (request.Curves is not null) { ValidateJson(request.Curves, "Curves", "paths", "curvePaths"); }
            if (request.Surfaces is not null) { ValidateJson(request.Surfaces, "Surfaces", "rings", "curveRings"); }

            var aoi = PolygonBuilderEx.FromJson(request.Aoi);
            var points = request.Points is null ? null : MultipointBuilderEx.FromJson(request.Points);
            var curves = request.Curves is null ? null : PolylineBuilderEx.FromJson(request.Curves);
            var surfaces = request.Surfaces is null ? null : PolygonBuilderEx.FromJson(request.Surfaces);
            Geometry?[] geometries = [aoi, points, curves, surfaces];
            foreach (var geometry in geometries.OfType<Geometry>()) {
                if (geometry.IsEmpty || geometry.SpatialReference is null) {
                    throw new InvalidDataException("Each supplied geometry must be nonempty and have a spatial reference.");
                }
                var extent = geometry.Extent;
                if (!double.IsFinite(extent.XMin) || !double.IsFinite(extent.YMin) || !double.IsFinite(extent.XMax) || !double.IsFinite(extent.YMax)) {
                    throw new InvalidDataException("Geometry coordinates must be finite.");
                }
            }
            if (aoi.Extent.Width <= 0 || aoi.Extent.Height <= 0) {
                throw new InvalidDataException("Aoi must have a nonzero width and height for point and line coverage.");
            }
            return (aoi, points, curves, surfaces);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or GeometryObjectException or ArgumentException) {
            throw new InvalidDataException("Invalid Esri geometry JSON. Aoi and Surfaces require polygons, Points requires a multipoint, and Curves requires a polyline.", exception);
        }
    }

    private static void ValidateJson(string json, string name, params string[] coordinateProperties) {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("spatialReference", out var spatialReference) || spatialReference.ValueKind != JsonValueKind.Object
            || !coordinateProperties.Any(property => root.TryGetProperty(property, out var coordinates) && coordinates.ValueKind == JsonValueKind.Array && coordinates.GetArrayLength() > 0)) {
            throw new InvalidDataException($"{name} must be Esri geometry JSON with coordinates and an explicit spatialReference.");
        }
        if (!spatialReference.TryGetProperty("wkid", out _) && !spatialReference.TryGetProperty("wkt", out _)) {
            throw new InvalidDataException($"{name}.spatialReference must contain wkid or wkt.");
        }
    }
}
