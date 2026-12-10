namespace DataCatalague.Api.Domain;

internal static class JobQc
{
    internal const string NotReady = "notReady";
    internal const string Pending = "pending";
    internal const string Approved = "approved";

    internal const string Approve = "approve";
    internal const string UndoApproval = "undoApproval";
    internal const string Reject = "reject";
    internal const string CompilationChanged = "compilationChanged";
    internal const int MaximumReasonLength = 4000;

    internal static string FromCompilation(string status) => status == JobStatus.Open ? NotReady : Pending;

    internal static string? Validate(string? action, string? reason) {
        if (action is not (Approve or UndoApproval or Reject)) {
            throw new InvalidDataException("Supply action as approve, undoApproval or reject.");
        }
        if (action == Reject) {
            if (reason is null || reason.Length > MaximumReasonLength || string.IsNullOrWhiteSpace(reason)) {
                throw new InvalidDataException("Supply a nonblank rejection reason of at most 4000 UTF-16 code units.");
            }
            return reason.Trim();
        }
        if (reason is not null) { throw new InvalidDataException("Only a rejection accepts a reason."); }
        return null;
    }

    internal static (string Compilation, string Qc)? Transition(string action, JobStatusSnapshot current) =>
        (action, current.Qc.Status) switch {
            (Approve, Pending) => (current.Status, Approved),
            (UndoApproval, Approved) => (current.Status, Pending),
            (Reject, Pending) => (JobStatus.Open, NotReady),
            (Approve, Approved) or (UndoApproval, Pending) => null,
            _ => throw new JobQcTransitionException(),
        };
}

internal sealed record JobQcSnapshot(
    string Status, DateTimeOffset? UpdatedAtUtc = null, string? UpdatedBy = null, JobQcRejection? Rejection = null);

internal sealed record JobQcRejection(Guid EventId, string Reason, DateTimeOffset OccurredAtUtc, string Actor);

internal sealed class JobQcTransitionException()
    : Exception("This QC action is not available for the current Job status.") { }
