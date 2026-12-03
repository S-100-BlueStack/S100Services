using DataCatalague.Api.Domain;
using DataCatalague.Api.Models;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;

namespace DataCatalague.Api.Services;

/// <summary>Lists workspaces across pipelines using ownership from Workspace coverage.</summary>
public sealed class WorkspaceQueryService(IPipelineRepository pipelines, WorkspaceService workspaces)
{
    public async Task<PagedResponse<WorkspaceListResponse>> ListAsync(string? pipelineId, string? owner, bool? unassigned, string? currentUser, int page, int pageSize, CancellationToken cancellationToken) {
        if (page < 1 || pageSize is < 1 or > PackageRepository.MaximumPageSize) { throw new InvalidDataException("Page must be positive and pageSize must be from 1 to 200."); }
        if (owner is not null && (string.IsNullOrWhiteSpace(owner) || unassigned == true)) { throw new InvalidDataException("Supply a nonempty owner or unassigned=true, not both."); }
        var cannotMatchOwner = false;
        if (owner is not null) {
            var filter = owner.Trim();
            if (string.Equals(filter, "current", StringComparison.OrdinalIgnoreCase)) {
                if (string.IsNullOrWhiteSpace(currentUser)) { throw new UnauthorizedAccessException("A signed-in username is required."); }
                owner = WorkspaceAccount.FromPrincipalName(currentUser);
                cannotMatchOwner = owner is null;
            }
            else {
                // Preserve both bare and PROD-qualified filters without collapsing any other domain.
                owner = WorkspaceAccount.FromPrincipalName(filter) ?? filter;
            }
        }
        if (pipelineId is not null && string.IsNullOrWhiteSpace(pipelineId)) { throw new InvalidDataException("Supply a valid pipeline identifier."); }
        var ids = pipelineId is null
            ? (await pipelines.GetPipelinesAsync(cancellationToken)).Select(p => p.Id!.Value).Order(StringComparer.Ordinal).ToArray()
            : [pipelineId];
        var selected = new List<(string PipelineId, Workspace Workspace)>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in ids) {
            var pipeline = await workspaces.GetPipelineAsync(id, cancellationToken);
            names.Add(id, pipeline.DisplayName);
            selected.AddRange(pipeline.Workspaces.OrderBy(w => w.Id, StringComparer.Ordinal).Select(workspace => (id, workspace)));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (cannotMatchOwner) { return new() { Items = [], TotalCount = 0, Page = page, PageSize = pageSize }; }

        var offset = ((long)page - 1) * pageSize;
        var filterOwnership = owner is not null || unassigned.HasValue;
        // Only owner filters need to inspect coverage outside the requested page.
        List<(string PipelineId, Workspace Workspace)> candidates = filterOwnership ? selected
            : offset >= selected.Count ? [] : selected.GetRange((int)offset, Math.Min(pageSize, selected.Count - (int)offset));
        var current = await workspaces.DescribeWorkspacesAsync(candidates, cancellationToken);
        var matches = new List<WorkspaceListResponse>(current.Length);
        for (var index = 0; index < current.Length; index++) {
            cancellationToken.ThrowIfCancellationRequested();
            var workspace = current[index];
            if (owner is not null && !string.Equals(workspace.Owner, owner, StringComparison.OrdinalIgnoreCase)) { continue; }
            if (unassigned is not null && (workspace.Owner is null) != unassigned.Value) { continue; }
            var id = candidates[index].PipelineId;
            matches.Add(new(id, names[id], workspace));
        }

        return new() {
            Items = !filterOwnership ? matches : offset >= matches.Count ? [] : matches.Skip((int)offset).Take(pageSize).ToArray(),
            TotalCount = filterOwnership ? matches.Count : selected.Count,
            Page = page,
            PageSize = pageSize,
        };
    }
}
