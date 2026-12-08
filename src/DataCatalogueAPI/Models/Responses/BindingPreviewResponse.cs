using System.Text.Json;

namespace DataCatalague.Api.Models.V1;

/// <summary>Complete prospective Workspace matches for one captured Package AOI and Pipeline, without an assignment.</summary>
/// <param name="PackageId">Canonical Package identifier.</param>
/// <param name="PipelineId">Canonical Pipeline identifier.</param>
/// <param name="Aoi">The evaluated stored AOI polygon as Esri JSON in its stored spatial reference.</param>
/// <param name="Workspaces">Complete matching Workspace polygons in Pipeline order; empty when none intersect.</param>
public sealed record BindingPreviewResponse(string PackageId, string PipelineId, JsonElement Aoi, IReadOnlyList<BindingPreviewWorkspaceResponse> Workspaces);

/// <summary>A matching Workspace and its complete stored polygon, without ownership or binding data.</summary>
public sealed record BindingPreviewWorkspaceResponse(string Id, string DisplayName, JsonElement Geometry);
