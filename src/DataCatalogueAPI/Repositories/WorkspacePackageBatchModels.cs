using ArcGIS.Core.Geometry;

namespace DataCatalague.Api.Repositories;

// ArcGIS geometries and exceptions stay within the dispatcher action; only JSON strings
// are returned to callers, so MVC never needs to own a geodatabase or feature handle.
internal sealed record WorkspaceGeometryRead(string Reference, CancellationToken CancellationToken, string? OwnerPipelineId = null, bool IncludeOwner = true);
internal sealed record WorkspaceGeometryReadResult(Polygon? Geometry, double ReadMs, Exception? Error, string? Owner = null, Exception? OwnerError = null);
internal sealed record WorkspacePackagePageQuery(string PipelineId, Polygon Geometry, int Page, int PageSize, CancellationToken CancellationToken, bool IncludeAoi = true);
internal sealed record WorkspacePackageRow(string PackageId, string? ShortId, string? AoiJson, ulong BindingPosition);

internal sealed record WorkspacePackagePageReadResult(
    IReadOnlyList<WorkspacePackageRow> Items,
    int TotalCount,
    double SpatialQueryMs,
    double PackageHydrationMs,
    int SpatialQueryCount,
    int AoiHydrationAttempts,
    Exception? Error);
