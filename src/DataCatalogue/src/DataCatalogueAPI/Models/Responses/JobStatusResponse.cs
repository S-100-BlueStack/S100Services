using DataCatalague.Api.Domain;

namespace DataCatalague.Api.Models.V1;

public record JobStatusResponse(string Status, string Revision, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy, JobQcResponse Qc)
{
    /// <summary>The committed event for the current Compilation attribution, if available.</summary>
    public Guid? CompilationEventId { get; init; }

    internal static JobStatusResponse FromSnapshot(JobStatusSnapshot status) =>
        new(status.Status, status.Revision, status.UpdatedAtUtc, status.UpdatedBy, JobQcResponse.FromSnapshot(status.Qc)) {
            CompilationEventId = status.CompilationEventId,
        };
}

public sealed record JobStatusMutationResponse(
    string Status, string Revision, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy, JobQcResponse Qc, bool Changed)
    : JobStatusResponse(Status, Revision, UpdatedAtUtc, UpdatedBy, Qc)
{
    internal static JobStatusMutationResponse FromResult((JobStatusSnapshot Status, bool Changed) result) {
        var current = result.Status;
        return new(current.Status, current.Revision, current.UpdatedAtUtc, current.UpdatedBy,
            JobQcResponse.FromSnapshot(current.Qc), result.Changed) {
            CompilationEventId = current.CompilationEventId,
        };
    }
}

public sealed record JobQcResponse(string Status, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy, JobQcRejectionResponse? Rejection)
{
    internal static JobQcResponse FromSnapshot(JobQcSnapshot qc) =>
        new(qc.Status, qc.UpdatedAtUtc, qc.UpdatedBy, qc.Rejection is { } rejection
            ? new(rejection.EventId, rejection.Reason, rejection.OccurredAtUtc, rejection.Actor) : null);
}

public sealed record JobQcRejectionResponse(Guid EventId, string Reason, DateTimeOffset OccurredAtUtc, string Actor);
