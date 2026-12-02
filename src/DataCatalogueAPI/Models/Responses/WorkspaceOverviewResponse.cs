using DataCatalague.Api.Domain;
using DataCatalague.Api.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DataCatalague.Api.Models.V1;

/// <summary>A Workspace's complete polygon and first page of current, Pipeline-bound Package memberships.</summary>
/// <remarks>
/// A null geometry or Package page indicates that part of the read failed; it never represents
/// an empty Workspace or zero Package matches. Clients should retry the existing individual route.
/// </remarks>
public sealed record WorkspaceOverviewResponse(
    WorkspaceOverviewSummary Workspace,
    string? EsriJSON,
    PagedResponse<WorkspacePackageResponse>? Packages);

/// <summary>Workspace summary with an omitted Owner when its authoritative read failed.</summary>
public sealed record WorkspaceOverviewSummary(
    string Id, string DisplayName, DisplayScale DisplayScale,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Owner,
    DateTimeOffset? LockedAtUtc);
