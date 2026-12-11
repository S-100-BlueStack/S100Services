using System.Security.Cryptography;
using System.Text.Json;

namespace DataCatalague.Api.Domain;

internal readonly record struct JobContext(string PackageId, string PipelineId, string WorkspaceId)
{
    internal string BindingId => $"{this.PackageId}::{this.PipelineId}";
}

internal static class JobStatus
{
    internal const string Open = "open";
    internal const string Done = "done";
    internal const string NoUpdate = "noUpdate";

    internal static bool IsValid(string? status) => status is Open or Done or NoUpdate;

    internal static bool IsRevision(string? revision) =>
        revision is { Length: 64 } && revision.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
}

internal sealed record JobStatusSnapshot(
    string Status, string Revision, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy, JobQcSnapshot Qc)
{
    internal Guid? CompilationEventId { get; init; }

    internal static JobStatusSnapshot Create(JobContext context, Guid round, Guid? changeId = null,
        string status = JobStatus.Open, DateTimeOffset? utc = null, string? actor = null, JobQcSnapshot? qc = null,
        Guid? compilationEventId = null) {
        // Hash an unambiguous tuple, including the committed bind and last change identities.
        // Stream versions advance for comments and other Workspaces, so they cannot be used here.
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { context.PackageId, context.PipelineId, context.WorkspaceId, round, changeId })));
        return new(status, revision, utc?.ToUniversalTime(), actor, qc ?? new(JobQc.FromCompilation(status))) {
            CompilationEventId = compilationEventId == Guid.Empty ? null : compilationEventId,
        };
    }
}

internal sealed class JobStatusConflictException(bool membershipChanged)
    : Exception(membershipChanged ? "The Package is no longer assigned in this Workspace."
        : "Job status changed. Refresh the Workspace membership before trying again.")
{
    internal string Reason => membershipChanged ? "jobMembershipChanged" : "jobStatusRevisionConflict";
}
