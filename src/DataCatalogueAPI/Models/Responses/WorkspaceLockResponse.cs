using System.Text.Json.Serialization;

namespace DataCatalague.Api.Models.V1;

/// <summary>Authoritative Workspace ownership at the time of the read.</summary>
public sealed record WorkspaceLockResponse(
    string PipelineId,
    string WorkspaceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Owner,
    bool IsOwnedByCurrentUser);
