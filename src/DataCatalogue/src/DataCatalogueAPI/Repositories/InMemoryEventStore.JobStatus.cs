using DataCatalague.Api.Domain;
using Eventuous;
using static DataCatalague.Api.Domain.Events.DispatcherEvents.V1;

namespace DataCatalague.Api.Repositories;

public sealed partial class InMemoryEventStore
{
    internal readonly record struct JobMembership(string PackageId, ulong BindingPosition);

    internal IReadOnlyList<JobStatusSnapshot> ReadJobStatuses(string pipelineId, string workspaceId,
        IReadOnlyList<JobMembership> members, StreamNameMap streams, CancellationToken token) {
        var statuses = new JobStatusSnapshot[members.Count];
        lock (this._gate) {
            for (var index = 0; index < statuses.Length; index++) {
                token.ThrowIfCancellationRequested();
                var member = members[index];
                var context = new JobContext(member.PackageId, pipelineId, workspaceId);
                var binding = this.FindStream(GetBindingStream(context, streams), false).JobBinding;
                if (binding is null || !binding.Matches(context) || binding.Position != member.BindingPosition) {
                    throw new InvalidOperationException("Current Job status is unavailable for the captured Workspace membership.");
                }
                statuses[index] = binding.GetStatus(context);
            }
        }
        token.ThrowIfCancellationRequested();
        return statuses;
    }

    internal (JobStatusSnapshot Status, bool Changed) ChangeJobStatus(JobContext context, string desired,
        string expectedRevision, string actor, StreamNameMap streams, CancellationToken token, ulong? bindingPosition = null) =>
        this.ChangeJobWorkflow(context, expectedRevision, streams, token, bindingPosition, (binding, current) => {
            if (current.Status == desired) { return null; }
            var utc = DateTimeOffset.UtcNow;
            if (current.Qc.Status == JobQc.Approved) {
                return new JobQcChanged(binding.BindingId, context.PackageId, context.PipelineId, context.WorkspaceId,
                    binding.Round, JobQc.CompilationChanged, current.Status, desired, current.Qc.Status,
                    JobQc.FromCompilation(desired), utc, actor);
            }
            return new JobStatusChanged(binding.BindingId, context.PackageId, context.PipelineId,
                context.WorkspaceId, binding.Round, current.Status, desired, utc, actor);
        });

    internal (JobStatusSnapshot Status, bool Changed) ChangeJobQc(JobContext context, string action, string? reason,
        string expectedRevision, string actor, StreamNameMap streams, CancellationToken token, ulong? bindingPosition = null) {
        reason = JobQc.Validate(action, reason);
        return this.ChangeJobWorkflow(context, expectedRevision, streams, token, bindingPosition, (binding, current) => {
            if (JobQc.Transition(action, current) is not { } next) { return null; }
            return new JobQcChanged(binding.BindingId, context.PackageId, context.PipelineId, context.WorkspaceId,
                binding.Round, action, current.Status, next.Compilation, current.Qc.Status, next.Qc, DateTimeOffset.UtcNow, actor, reason);
        });
    }

    private (JobStatusSnapshot Status, bool Changed) ChangeJobWorkflow(JobContext context, string expectedRevision,
        StreamNameMap streams, CancellationToken token, ulong? bindingPosition,
        Func<BindingJobProjection, JobStatusSnapshot, object?> createEvent) {
        lock (this._gate) {
            token.ThrowIfCancellationRequested();
            var name = GetBindingStream(context, streams);
            var stream = this.FindJobBindingStream(context, name);
            var binding = stream?.JobBinding;
            if (stream is null || binding is null || (bindingPosition.HasValue && binding.Position != bindingPosition.Value)) {
                throw new JobStatusConflictException(membershipChanged: true);
            }
            var current = binding.GetStatus(context);
            if (current.Revision != expectedRevision) { throw new JobStatusConflictException(membershipChanged: false); }
            var change = createEvent(binding, current);
            token.ThrowIfCancellationRequested();
            if (change is null) { return (current, false); }

            // Compare the shared context revision and append one logical transition under the same lock.
            // Other Workspace transitions or comments can advance the stream without invalidating this token.
            this.CommitToStream(name, stream, new ExpectedStreamVersion(stream.Version), [new(Guid.NewGuid(), change, new())]);
            return (binding.GetStatus(context), true);
        }
    }

    internal ulong? GetJobBindingPosition(JobContext context, StreamNameMap streams, CancellationToken token) {
        lock (this._gate) {
            token.ThrowIfCancellationRequested();
            return this.FindJobBindingStream(context, GetBindingStream(context, streams))?.JobBinding?.Position;
        }
    }

    // Distinguish an ordinary unassigned context from lost evidence for a recorded binding.
    private InMemoryStream? FindJobBindingStream(JobContext context, StreamName name) {
        if (!this._storage.TryGetValue(name, out var stream)) {
            if (this._packageBindingStreams.TryGetValue(context.PackageId, out var retained) && retained.Contains(name)) {
                throw new InvalidOperationException("The recorded Job binding stream is unavailable.");
            }
            return null;
        }
        if (stream.JobBindingEvidenceMissing || stream.JobBinding?.Matches(context) == false) {
            throw new InvalidOperationException("The current Job assignment round could not be verified.");
        }
        return stream;
    }

    private static StreamName GetBindingStream(JobContext context, StreamNameMap streams) =>
        streams.GetStreamName(new BindingId(context.BindingId));
}

/// <summary>Derived from the committed bind and status envelopes of one retained binding round.</summary>
internal sealed class BindingJobProjection(Binded bind, Guid round, int revision, ulong position)
{
    private readonly Dictionary<string, JobStatusSnapshot> _latest = new(StringComparer.Ordinal);

    internal Guid Round => round;
    internal int Revision => revision;
    internal ulong Position => position;
    internal string BindingId => bind.BindingId;

    internal bool Matches(JobContext context) => this.Matches(context.BindingId, context.PackageId, context.PipelineId);

    internal bool Matches(string bindingId, string packageId, string pipelineId) =>
        bind.BindingId == bindingId && bind.PackageId == packageId && bind.PipelineId == pipelineId;

    internal JobStatusSnapshot GetStatus(JobContext context) =>
        this._latest.TryGetValue(context.WorkspaceId, out var current) ? current : JobStatusSnapshot.Create(context, this.Round);

    internal void Record(StreamEvent item, JobStatusChanged change) {
        if (change.AssignmentRoundId != this.Round || !this.Matches(change.BindingId, change.PackageId, change.PipelineId)) { return; }
        var context = new JobContext(change.PackageId, change.PipelineId, change.WorkspaceId);
        this._latest[change.WorkspaceId] = JobStatusSnapshot.Create(context, this.Round, item.Id,
            change.After, change.UTC, change.Actor, compilationEventId: item.Id);
    }

    internal void Record(StreamEvent item, JobQcChanged change) {
        if (change.AssignmentRoundId != this.Round || !this.Matches(change.BindingId, change.PackageId, change.PipelineId)) { return; }
        var context = new JobContext(change.PackageId, change.PipelineId, change.WorkspaceId);
        var previous = this.GetStatus(context);
        var compilationChanged = change.CompilationBefore != change.CompilationAfter;
        var utc = change.UTC.ToUniversalTime();
        var qc = change.Action == JobQc.CompilationChanged
            ? new JobQcSnapshot(change.QcAfter)
            : new JobQcSnapshot(change.QcAfter, utc, change.Actor,
                change.Action == JobQc.Reject ? new(item.Id, change.Reason!, utc, change.Actor) : null);

        // A QC-only event owns the next revision but leaves the Compilation evidence intact.
        this._latest[change.WorkspaceId] = JobStatusSnapshot.Create(context, this.Round, item.Id, change.CompilationAfter,
            compilationChanged ? utc : previous.UpdatedAtUtc, compilationChanged ? change.Actor : previous.UpdatedBy, qc,
            compilationChanged ? item.Id : previous.CompilationEventId);
    }
}
