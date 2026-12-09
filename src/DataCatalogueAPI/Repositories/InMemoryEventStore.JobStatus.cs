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
        string expectedRevision, string actor, StreamNameMap streams, CancellationToken token) {
        lock (this._gate) {
            token.ThrowIfCancellationRequested();
            var name = GetBindingStream(context, streams);
            var stream = this.FindStream(name, false);
            var binding = stream.JobBinding;
            if (binding is null || !binding.Matches(context)) { throw new JobStatusConflictException(membershipChanged: true); }
            var current = binding.GetStatus(context);
            if (current.Revision != expectedRevision) { throw new JobStatusConflictException(membershipChanged: false); }
            if (current.Status == desired) { return (current, false); }

            var change = new JobStatusChanged(binding.BindingId, context.PackageId, context.PipelineId,
                context.WorkspaceId, binding.Round, current.Status, desired, DateTimeOffset.UtcNow, actor);
            token.ThrowIfCancellationRequested();
            // The context comparison and append share one short synchronous store boundary.
            // Other Workspace statuses or comments can advance the stream without invalidating this token.
            this.CommitToStream(name, stream, new ExpectedStreamVersion(stream.Version), [new(Guid.NewGuid(), change, new())]);
            return (binding.GetStatus(context), true);
        }
    }

    internal bool HasJobBinding(JobContext context, StreamNameMap streams, CancellationToken token) {
        lock (this._gate) {
            token.ThrowIfCancellationRequested();
            return this.FindStream(GetBindingStream(context, streams), false).JobBinding?.Matches(context) == true;
        }
    }

    private static StreamName GetBindingStream(JobContext context, StreamNameMap streams) =>
        streams.GetStreamName(new BindingId(context.BindingId));
}

/// <summary>Derived from the committed bind and status envelopes of one retained binding round.</summary>
internal sealed class BindingJobProjection(Binded bind, Guid round, int revision, ulong position)
{
    private readonly Dictionary<string, StreamEvent> _latest = new(StringComparer.Ordinal);

    internal Guid Round => round;
    internal int Revision => revision;
    internal ulong Position => position;
    internal string BindingId => bind.BindingId;

    internal bool Matches(JobContext context) => this.Matches(context.BindingId, context.PackageId, context.PipelineId);

    internal bool Matches(string bindingId, string packageId, string pipelineId) =>
        bind.BindingId == bindingId && bind.PackageId == packageId && bind.PipelineId == pipelineId;

    internal JobStatusSnapshot GetStatus(JobContext context) {
        if (this._latest.TryGetValue(context.WorkspaceId, out var item) && item.Payload is JobStatusChanged change) {
            return JobStatusSnapshot.Create(context, this.Round, item.Id, change.After, change.UTC, change.Actor);
        }
        return JobStatusSnapshot.Create(context, this.Round);
    }

    internal void Record(StreamEvent item, JobStatusChanged change) {
        if (change.AssignmentRoundId == this.Round && this.Matches(change.BindingId, change.PackageId, change.PipelineId)) {
            this._latest[change.WorkspaceId] = item;
        }
    }
}
