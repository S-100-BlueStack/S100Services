using System.Text.Json.Serialization;
using DataCatalague.Api.Domain;

namespace DataCatalague.Api.Models.V1;

/// <summary>A bounded, newest-first page of recorded events for one canonical package.</summary>
public sealed record PackageHistoryResponse(string PackageId, IReadOnlyList<PackageHistoryEventResponse> Items, Guid? NextBefore)
{
    /// <summary>Present only when the caller selects version 2 or later.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ContractVersion { get; init; }
}

/// <summary>A safe history projection. Actor is null when the stored event did not record one.</summary>
/// <param name="Id">The stored event identifier, also used as the continuation cursor.</param>
/// <param name="EventType">The application history event type, not the serialized event-store type.</param>
/// <param name="OccurredAtUtc">The timestamp recorded by the domain event.</param>
/// <param name="Actor">The recorded Windows account, System for explicitly identified internal initialization, or null when unknown.</param>
/// <param name="PipelineId">The related pipeline identifier for binding events only.</param>
/// <param name="PipelineName">The current pipeline display name when available; not a historical name.</param>
/// <param name="Severity">The exact unsigned decimal severity for severity events only.</param>
/// <param name="CommentText">The committed plain text for comment and discard events.</param>
public sealed record PackageHistoryEventResponse(Guid Id, string EventType, DateTimeOffset OccurredAtUtc, string? Actor, string? PipelineId, string? PipelineName, string? Severity, string? CommentText = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? OperationId { get; init; }

    /// <summary>Correlates the changed metadata, Severity and descriptions committed in one edit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? EditOperationId { get; init; }

    /// <summary>Field changes in stream revision order, calculated before pagination.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PackageHistoryFieldChangeResponse>? Changes { get; init; }

    /// <summary>Exact ordered snapshots, present only for a descriptionsUpdated event in version 2 or later.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackageHistoryDescriptionChangeResponse? DescriptionChange { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackageGeometryChange? GeometryChange { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackageHistoryJobStatusChangeResponse? JobStatusChange { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackageHistoryJobQcChangeResponse? JobQcChange { get; init; }
}

/// <summary>Compilation status changed in a specific Workspace and assignment round.</summary>
public sealed record PackageHistoryJobStatusChangeResponse(
    string WorkspaceId, Guid AssignmentRoundId, string Before, string After)
{
    /// <summary>The current Workspace label when available.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkspaceName { get; init; }
}

/// <summary>QC workflow evidence from one committed contextual Job event.</summary>
public sealed record PackageHistoryJobQcChangeResponse(
    string WorkspaceId, Guid AssignmentRoundId, string Action, string CompilationBefore, string CompilationAfter,
    string QcBefore, string QcAfter, string? Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkspaceName { get; init; }
}

public sealed record PackageHistoryDescriptionChangeResponse(
    bool PreviousValueAvailable, IReadOnlyList<PackageDescription>? Before, IReadOnlyList<PackageDescription> After);

/// <summary>Raw text or exact decimal severity. Null is a known value only when previousValueAvailable is true.</summary>
public sealed record PackageHistoryFieldChangeResponse(string Field, bool PreviousValueAvailable, string? Before, string? After);
