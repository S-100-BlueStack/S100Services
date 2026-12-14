using DataCatalague.Api.Domain;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DataCatalague.Api.Models.V1;

/// <summary>A workspace and its current responsibility owner.</summary>
public sealed record WorkspaceResponse(string Id, string DisplayName, DisplayScale DisplayScale, string? Owner, DateTimeOffset? LockedAtUtc)
{
    internal static WorkspaceResponse FromState(Workspace workspace, string? owner) => new(workspace.Id, workspace.DisplayName, workspace.DisplayScale, owner, null);
}

/// <summary>A bound package whose stored AOI intersects the workspace.</summary>
/// <param name="PackageId">The catalogue package identifier.</param>
/// <param name="ShortId">The source-facing package identifier.</param>
/// <param name="Aoi">The current simplified package AOI as an Esri JSON object with its stored spatial reference. Omitted only for includeAoi=false.</param>
/// <param name="JobStatus">Current Compilation status in this assignment round and Workspace.</param>
public sealed record WorkspacePackageResponse(string PackageId, string? ShortId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Aoi,
    JobStatusResponse JobStatus);

/// <summary>A workspace and its complete coverage polygon.</summary>
public sealed record WorkspaceDetailResponse(WorkspaceResponse Workspace, string EsriJSON);

/// <summary>A workspace with the pipeline identifiers needed to open its package list.</summary>
public sealed record WorkspaceListResponse(string PipelineId, string PipelineDisplayName, WorkspaceResponse Workspace);
