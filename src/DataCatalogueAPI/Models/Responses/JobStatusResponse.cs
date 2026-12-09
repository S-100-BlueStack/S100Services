using DataCatalague.Api.Domain;

namespace DataCatalague.Api.Models.V1;

public record JobStatusResponse(string Status, string Revision, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy)
{
    internal static JobStatusResponse FromSnapshot(JobStatusSnapshot status) =>
        new(status.Status, status.Revision, status.UpdatedAtUtc, status.UpdatedBy);
}

public sealed record JobStatusMutationResponse(
    string Status, string Revision, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy, bool Changed)
    : JobStatusResponse(Status, Revision, UpdatedAtUtc, UpdatedBy);
