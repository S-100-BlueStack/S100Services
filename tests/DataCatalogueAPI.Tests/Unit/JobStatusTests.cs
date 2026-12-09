using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Commands;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalague.Api.Services.Commands;
using Eventuous;
using Microsoft.Extensions.Logging.Abstractions;
using static DataCatalague.Api.Domain.Events.DispatcherEvents.V1;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class JobStatusTests
{
    private static readonly StreamNameMap Streams = new();
    private const string Actor = @"PROD\B100001";
    private const string BindingKey = "package::pipeline";
    private static readonly JobContext A = new("package", "pipeline", "area-a");
    private static readonly JobContext B = A with { WorkspaceId = "area-b" };

    [Fact]
    public async Task Every_transition_is_explicit_and_no_op_preserves_the_receipt() {
        var store = new InMemoryEventStore();
        var bindingPosition = await Bind(store);
        var current = Read(store, A, bindingPosition);
        Assert.Equal("open", current.Status);
        Assert.Null(current.UpdatedBy);
        Assert.Null(current.UpdatedAtUtc);
        Assert.True(JobStatus.IsRevision(current.Revision));
        var tokens = new HashSet<string> { current.Revision };

        // Walk each directed edge exactly once and finish back at Open.
        string[] transitions = ["done", "noUpdate", "done", "open", "noUpdate", "open"];
        foreach (var desired in transitions) {
            var previous = current;
            var change = Write(store, A, desired, previous.Revision);
            Assert.True(change.Changed);
            current = change.Status;
            Assert.Equal(desired, current.Status);
            Assert.Equal(Actor, current.UpdatedBy);
            Assert.NotNull(current.UpdatedAtUtc);
            Assert.True(tokens.Add(current.Revision));
            Assert.Equal(current, Read(store, A, bindingPosition));
            Assert.Equal((current, false), Write(store, A, desired, current.Revision));
            Assert.Equal("jobStatusRevisionConflict",
                Assert.Throws<JobStatusConflictException>(() => Write(store, A, desired, previous.Revision)).Reason);
        }
        var events = await ReadBindingEvents(store);
        Assert.Equal(7, events.Count);
        Assert.Equal(events.Count, events.Select(item => item.Id).Distinct().Count());
        Assert.All(events.Skip(1), item => Assert.Equal(events[0].Id, Assert.IsType<JobStatusChanged>(item.Payload).AssignmentRoundId));

        var replay = new InMemoryEventStore();
        await replay.AppendEvents(BindingStream(), ExpectedStreamVersion.NoStream,
            events.Select(item => new NewStreamEvent(item.Id, item.Payload!, new())).ToArray(), default);
        Assert.Equal(current, Read(replay, A, 0));
        Assert.Equal(Read(store, B, bindingPosition), Read(replay, B, 0));
        var before = Assert.IsType<Binded>(events[0].Payload);
        var state = (await replay.LoadState<BindingState, BindingId>(Streams, new(BindingKey), true, default)).State;
        Assert.True(state.IsActive);
        Assert.Equal(before.UTC, state.LastUpdatedUtc);
    }

    [Fact]
    public async Task Simultaneous_writers_share_a_stream_but_compare_contexts_independently() {
        var store = new InMemoryEventStore();
        var position = await Bind(store);
        var otherPipeline = A with { PipelineId = "other" };
        var otherPosition = await Bind(store, otherPipeline);
        var other = Read(store, otherPipeline, otherPosition);
        var initialA = Read(store, A, position);
        var initialB = Read(store, B, position);
        Assert.NotEqual(initialA.Revision, initialB.Revision);
        Assert.NotEqual(initialA.Revision, other.Revision);
        Assert.Throws<JobStatusConflictException>(() => Write(store, A, "done", initialB.Revision));

        var commands = new BindingCommandService(store);
        (await commands.Handle(new DispatcherCommands.AddBindingComment(BindingKey, Guid.NewGuid(), "Retained note", Actor), default)).ThrowIfError();

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> Compete(JobContext context, string revision, string desired) => Task.Run(async () => {
            await start.Task;
            try { return Write(store, context, desired, revision).Changed; }
            catch (JobStatusConflictException exception) when (exception.Reason == "jobStatusRevisionConflict") { return false; }
        });
        var first = Compete(A, initialA.Revision, "done");
        var second = Compete(A, initialA.Revision, "noUpdate");
        var independent = Compete(B, initialB.Revision, "done");
        start.SetResult();
        var result = await Task.WhenAll(first, second, independent).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotEqual(result[0], result[1]);
        Assert.True(result[2]);
        Assert.Equal("done", Read(store, B, position).Status);
        Assert.Equal(other, Read(store, otherPipeline, otherPosition));
        var events = await ReadBindingEvents(store);
        Assert.Single(events, item => item.Payload is BindingCommentAdded);
        Assert.Equal(2, events.Count(item => item.Payload is JobStatusChanged));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            store.ChangeJobStatus(A, "open", Read(store, A, position).Revision, Actor, Streams, canceled.Token));
        Assert.Equal(events.Count, (await ReadBindingEvents(store)).Count);
    }

    [Fact]
    public async Task Rebind_rejects_old_membership_and_tokens_while_history_retains_rounds_and_actor() {
        var store = new InMemoryEventStore();
        var packages = new PackageCommandService(store);
        foreach (var id in new[] { "package", "unrelated" }) {
            (await packages.Handle(new PackagesCommands.CreatePackage(id, "test", "input.zip",
                "https://example.org/input.zip", "aoi", ulong.MaxValue, null, null), default)).ThrowIfError();
        }
        var packageStream = Streams.GetStreamName(new PackageId(A.PackageId));
        var now = DateTimeOffset.UtcNow;
        var shape = new PackageGeometrySummary(true, 1, 1, 5, ["polygon"]);
        var evidence = new PackageGeometryChange([new PackageGeometryGroupChange("aoi", "replace", shape, shape)]);
        await store.AppendEvents(packageStream, new ExpectedStreamVersion(1), [
            new(Guid.NewGuid(), new DescriptionsUpdated([new("en", "Example description")], now, Actor, Guid.NewGuid()), new()),
            new(Guid.NewGuid(), new GeometryReplaced("new-aoi", new(null, null, null), now, Actor: Actor) { GeometryChange = evidence }, new()),
        ], default);
        var before = store.ReadPackageStream(packageStream, default)!.Select(item => item.Id).ToArray();
        var firstRound = await Bind(store);
        var initial = Read(store, A, firstRound);
        var done = Write(store, A, "done", initial.Revision).Status;
        var bindings = new BindingCommandService(store);
        (await bindings.Handle(new DispatcherCommands.Unbind(BindingKey), default)).ThrowIfError();
        Assert.Equal("jobMembershipChanged", Assert.Throws<JobStatusConflictException>(() => Write(store, A, "open", done.Revision)).Reason);
        var restored = await bindings.Handle(new DispatcherCommands.RestoreBinding(BindingKey), default);
        restored.ThrowIfError();
        var secondRound = restored.Get()!.GlobalPosition;
        Assert.Throws<InvalidOperationException>(() => Read(store, A, firstRound));
        var reopened = Read(store, A, secondRound);
        Assert.Equal("open", reopened.Status);
        Assert.NotEqual(initial.Revision, reopened.Revision);
        Assert.Equal("jobStatusRevisionConflict", Assert.Throws<JobStatusConflictException>(() => Write(store, A, "open", done.Revision)).Reason);
        Write(store, A, "noUpdate", reopened.Revision);
        Assert.Equal(before, store.ReadPackageStream(packageStream, default)!.Select(item => item.Id).ToArray());

        var history = new PackageHistoryService(store, Streams,
            new InMemoryPipelineRepository(NullLogger<InMemoryPipelineRepository>.Instance));
        var page = (await history.GetAsync(A.PackageId, null, 1, default, 4))!;
        var rest = (await history.GetAsync(A.PackageId, page.NextBefore, 100, default, 4))!;
        var all = page.Items.Concat(rest.Items).ToArray();
        var changes = all.Where(item => item.EventType == "jobStatusChanged").ToArray();
        Assert.Equal(4, page.ContractVersion);
        Assert.Equal(2, changes.Length);
        Assert.Equal(2, changes.Select(change => change.JobStatusChange!.AssignmentRoundId).Distinct().Count());
        Assert.All(changes, change => {
            Assert.Equal(A.PipelineId, change.PipelineId);
            Assert.Equal(A.WorkspaceId, change.JobStatusChange!.WorkspaceId);
            Assert.Equal("open", change.JobStatusChange.Before);
            Assert.Equal(Actor, change.Actor);
            Assert.Equal(Actor, history.FindEvent(A.PackageId, change.Id, default)!.Actor);
            Assert.Null(history.FindEvent("unrelated", change.Id, default));
            Assert.Contains(all, item => item.EventType == "pipelineAssigned" && item.Id == change.JobStatusChange.AssignmentRoundId);
        });
        Assert.Contains(changes, item => item.JobStatusChange!.After == "noUpdate");
        Assert.Contains(changes, item => item.JobStatusChange!.After == "done");
        Assert.Contains(all, item => item.Severity == "18446744073709551615");
        Assert.Same(evidence, Assert.Single(all, item => item.EventType == "geometryReplaced").GeometryChange);
        Assert.NotNull(Assert.Single(all, item => item.EventType == "descriptionsUpdated").DescriptionChange);
        foreach (var version in new[] { 1, 2, 3 }) {
            await Assert.ThrowsAsync<PackageHistoryUpgradeException>(() => history.GetAsync(A.PackageId, null, 1, default, version));
            await Assert.ThrowsAsync<PackageHistoryUpgradeException>(() => history.GetAsync(A.PackageId, page.NextBefore, 1, default, version));
            Assert.NotNull(await history.GetAsync("unrelated", null, 1, default, version));
        }
    }

    [Fact]
    public async Task Stream_recreation_cannot_reuse_default_open_at_the_same_stream_version() {
        var store = new InMemoryEventStore();
        var originalPosition = await Bind(store);
        var original = Read(store, A, originalPosition);
        await store.DeleteStream(BindingStream(), new ExpectedStreamVersion(0), default);
        await Assert.ThrowsAsync<StreamNotFound>(async () => { await ReadBindingEvents(store); });
        Assert.Throws<InvalidOperationException>(() => Read(store, A, originalPosition));

        var currentPosition = await Bind(store);
        Assert.Equal(0UL, (ulong)Assert.Single(await ReadBindingEvents(store)).Revision);
        Assert.NotEqual(original.Revision, Read(store, A, currentPosition).Revision);
        Assert.Throws<JobStatusConflictException>(() => Write(store, A, "done", original.Revision));
        await store.TruncateStream(BindingStream(), new StreamTruncatePosition(0), ExpectedStreamVersion.Any, default);
        Assert.Throws<InvalidOperationException>(() => Read(store, A, currentPosition));
    }

    private static async Task<ulong> Bind(InMemoryEventStore store, JobContext? context = null) {
        var key = context ?? A;
        var result = await new BindingCommandService(store).Handle(
            new DispatcherCommands.Bind($"{key.PackageId}::{key.PipelineId}", key.PackageId, key.PipelineId), default);
        result.ThrowIfError();
        return result.Get()!.GlobalPosition;
    }

    private static StreamName BindingStream() => Streams.GetStreamName(new BindingId(BindingKey));

    private static JobStatusSnapshot Read(InMemoryEventStore store, JobContext context, ulong position) =>
        Assert.Single(store.ReadJobStatuses(context.PipelineId, context.WorkspaceId,
            [new(context.PackageId, position)], Streams, default));

    private static (JobStatusSnapshot Status, bool Changed) Write(InMemoryEventStore store, JobContext context, string desired, string revision) =>
        store.ChangeJobStatus(context, desired, revision, Actor, Streams, default);

    private static async Task<IReadOnlyList<StreamEvent>> ReadBindingEvents(InMemoryEventStore store) {
        var events = new List<StreamEvent>();
        await foreach (var item in store.ReadEvents(BindingStream(), new StreamReadPosition(0), 0, default)) { events.Add(item); }
        return events;
    }
}
