using System.Security.Cryptography;
using System.Text.Json;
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
        Assert.Null(current.CompilationEventId);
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
            var retained = (await ReadBindingEvents(store))[^1];
            var changeEvent = Assert.IsType<JobStatusChanged>(retained.Payload);
            Assert.NotEqual(Guid.Empty, retained.Id);
            Assert.Equal((retained.Id, changeEvent.Actor, changeEvent.UTC),
                (current.CompilationEventId!.Value, current.UpdatedBy, current.UpdatedAtUtc!.Value));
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
        var winner = Read(store, A, position);
        var winningEvent = Assert.Single(events, item => item.Payload is JobStatusChanged change && change.WorkspaceId == A.WorkspaceId);
        Assert.Equal(winningEvent.Id, winner.CompilationEventId);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            store.ChangeJobStatus(A, "open", Read(store, A, position).Revision, Actor, Streams, canceled.Token));
        Assert.Equal(events.Count, (await ReadBindingEvents(store)).Count);
        Assert.Equal(winner, Read(store, A, position));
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
        Assert.Null(reopened.CompilationEventId);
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
        Assert.Contains(changes, item => item.Id == done.CompilationEventId && item.JobStatusChange!.After == "done");
        Assert.Contains(all, item => item.Severity == "18446744073709551615");
        Assert.Same(evidence, Assert.Single(all, item => item.EventType == "geometryReplaced").GeometryChange);
        Assert.NotNull(Assert.Single(all, item => item.EventType == "descriptionsUpdated").DescriptionChange);
        foreach (var version in new[] { 1, 2, 3 }) {
            await Assert.ThrowsAsync<PackageHistoryUpgradeException>(() => history.GetAsync(A.PackageId, null, 1, default, version));
            await Assert.ThrowsAsync<PackageHistoryUpgradeException>(() => history.GetAsync(A.PackageId, page.NextBefore, 1, default, version));
            Assert.NotNull(await history.GetAsync("unrelated", null, 1, default, version));
        }
        Assert.Equal(5, (await history.GetAsync(A.PackageId, null, 100, default, 5))!.ContractVersion);

        var second = Read(store, A, secondRound);
        var approval = store.ChangeJobQc(A, "approve", null, second.Revision, Actor, Streams, default).Status;
        var undone = store.ChangeJobQc(A, "undoApproval", null, approval.Revision, Actor, Streams, default).Status;
        var rejected = store.ChangeJobQc(A, "reject", "Correct data", undone.Revision, Actor, Streams, default).Status;
        (await bindings.Handle(new DispatcherCommands.Unbind(BindingKey), default)).ThrowIfError();
        var lastRestore = await bindings.Handle(new DispatcherCommands.RestoreBinding(BindingKey), default);
        lastRestore.ThrowIfError();
        var latest = Read(store, A, lastRestore.Get()!.GlobalPosition);
        Assert.Equal("open", latest.Status);
        Assert.Null(latest.CompilationEventId);

        var replay = new InMemoryEventStore();
        await replay.AppendEvents(BindingStream(), ExpectedStreamVersion.NoStream,
            (await ReadBindingEvents(store)).Select(item => new NewStreamEvent(item.Id, item.Payload!, new())).ToArray(), default);
        var replayPosition = replay.GetJobBindingPosition(A, Streams, default);
        Assert.NotNull(replayPosition);
        Assert.Equal(latest, Read(replay, A, replayPosition.Value));

        var full = (await history.GetAsync(A.PackageId, null, 100, default, 5))!;
        var rejection = Assert.Single(full.Items, item => item.Id == rejected.Qc.Rejection!.EventId);
        Assert.Equal("jobQcChanged", rejection.EventType);
        Assert.Equal(rejection.Id, rejected.CompilationEventId);
        Assert.Equal(Actor, rejection.Actor);
        Assert.Equal(rejected.UpdatedAtUtc, rejection.OccurredAtUtc);
        Assert.Equal((A.WorkspaceId, "reject", "noUpdate", "open", "pending", "notReady", "Correct data"),
            (rejection.JobQcChange!.WorkspaceId, rejection.JobQcChange.Action, rejection.JobQcChange.CompilationBefore,
             rejection.JobQcChange.CompilationAfter, rejection.JobQcChange.QcBefore, rejection.JobQcChange.QcAfter, rejection.JobQcChange.Reason));
        Assert.Contains(full.Items, item => item.Id == rejection.JobQcChange.AssignmentRoundId && item.EventType == "pipelineAssigned");
        Assert.Equal("Correct data", history.FindEvent(A.PackageId, rejection.Id, default)!.JobQcChange!.Reason);
        Assert.Null(history.FindEvent("unrelated", rejection.Id, default));
        var oldest = full.Items[^1].Id;
        Assert.Empty((await history.GetAsync(A.PackageId, oldest, 1, default, 5))!.Items);
        foreach (var version in new[] { 1, 2, 3, 4 }) {
            foreach (var cursor in new Guid?[] { null, rejection.Id, oldest }) {
                var exception = await Assert.ThrowsAsync<PackageHistoryUpgradeException>(() =>
                    history.GetAsync(A.PackageId, cursor, 1, default, version));
                Assert.Contains("contractVersion=5", exception.Message);
            }
        }
        Assert.NotNull(Assert.Single(full.Items, item => item.EventType == "descriptionsUpdated").DescriptionChange);
        Assert.Same(evidence, Assert.Single(full.Items, item => item.EventType == "geometryReplaced").GeometryChange);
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

    [Theory]
    [InlineData("done", "noUpdate")]
    [InlineData("noUpdate", "done")]
    [InlineData("done", "open")]
    [InlineData("noUpdate", "open")]
    public async Task Qc_transitions_keep_separate_evidence_and_replay_one_event_per_change(string outcome, string nextOutcome) {
        const string reviewer = @"PROD\B100002";
        var store = new InMemoryEventStore();
        var position = await Bind(store);
        var initial = Read(store, A, position);
        var independent = Read(store, B, position);
        Assert.Equal(new JobQcSnapshot("notReady"), initial.Qc);
        foreach (var action in new[] { "approve", "undoApproval", "reject" }) {
            Assert.Throws<JobQcTransitionException>(() => Review(action, initial.Revision, action == "reject" ? "Reason" : null));
        }
        var completed = Write(store, A, outcome, initial.Revision).Status;
        Assert.Equal(new JobQcSnapshot("pending"), completed.Qc);
        Assert.Equal((completed, false), Review("undoApproval", completed.Revision));

        var (approved, approvedChanged) = Review("approve", completed.Revision);
        Assert.True(approvedChanged);
        Assert.NotEqual(completed.Revision, approved.Revision);
        Assert.Equal("approved", approved.Qc.Status);
        Assert.Equal(outcome, approved.Status);
        Assert.Equal(completed.UpdatedAtUtc, approved.UpdatedAtUtc);
        Assert.Equal(completed.CompilationEventId, approved.CompilationEventId);
        Assert.Equal(Actor, approved.UpdatedBy);
        Assert.Equal(reviewer, approved.Qc.UpdatedBy);
        Assert.NotNull(approved.Qc.UpdatedAtUtc);
        Assert.Equal((approved, false), Write(store, A, outcome, approved.Revision));
        Assert.Equal((approved, false), Review("approve", approved.Revision));
        Assert.Equal("jobStatusRevisionConflict",
            Assert.Throws<JobStatusConflictException>(() => Review("approve", completed.Revision)).Reason);
        Assert.Throws<JobQcTransitionException>(() => Review("reject", approved.Revision, "Reason"));
        Assert.Equal(approved, Read(store, A, position));

        var (pending, undone) = Review("undoApproval", approved.Revision);
        Assert.True(undone);
        Assert.Equal("pending", pending.Qc.Status);
        Assert.Equal(reviewer, pending.Qc.UpdatedBy);
        Assert.NotNull(pending.Qc.UpdatedAtUtc);
        Assert.Equal(completed.UpdatedAtUtc, pending.UpdatedAtUtc);
        Assert.Equal(completed.CompilationEventId, pending.CompilationEventId);
        Assert.Equal(Actor, pending.UpdatedBy);
        Assert.Equal((pending, false), Review("undoApproval", pending.Revision));
        var (rejected, rejectionChanged) = Review("reject", pending.Revision, "  Ret geometri.\nPrøv igen.  ");
        Assert.True(rejectionChanged);
        Assert.Equal("open", rejected.Status);
        Assert.Equal("notReady", rejected.Qc.Status);
        Assert.Equal(rejected.UpdatedAtUtc, rejected.Qc.UpdatedAtUtc);
        Assert.Equal(reviewer, rejected.UpdatedBy);
        Assert.Equal(reviewer, rejected.Qc.UpdatedBy);
        var rejection = Assert.IsType<JobQcRejection>(rejected.Qc.Rejection);
        Assert.Equal("Ret geometri.\nPrøv igen.", rejection.Reason);
        Assert.Equal(rejected.UpdatedAtUtc, rejection.OccurredAtUtc);
        Assert.Equal(reviewer, rejection.Actor);
        Assert.Equal((rejected, false), Write(store, A, "open", rejected.Revision));
        Assert.Equal("jobStatusRevisionConflict",
            Assert.Throws<JobStatusConflictException>(() => Review("reject", pending.Revision, "Reason")).Reason);

        var recompleted = Write(store, A, outcome, rejected.Revision).Status;
        Assert.Equal(new JobQcSnapshot("pending"), recompleted.Qc);
        var reapproved = Review("approve", recompleted.Revision).Status;
        var switched = Write(store, A, nextOutcome, reapproved.Revision).Status;
        Assert.Equal(nextOutcome, switched.Status);
        Assert.Equal(Actor, switched.UpdatedBy);
        var nextQc = nextOutcome == "open" ? "notReady" : "pending";
        Assert.Equal(new JobQcSnapshot(nextQc), switched.Qc);
        Assert.Equal(independent, Read(store, B, position));

        var events = await ReadBindingEvents(store);
        var decisions = events.Where(item => item.Payload is JobQcChanged).ToArray();
        Assert.Equal(new[] { "approve", "undoApproval", "reject", "approve", "compilationChanged" },
            decisions.Select(item => ((JobQcChanged)item.Payload!).Action));
        Assert.Equal(rejection.EventId, decisions[2].Id);
        Assert.Equal(rejection.EventId, rejected.CompilationEventId);
        Assert.Equal(events[1].Id, completed.CompilationEventId);
        Assert.Equal(events[5].Id, recompleted.CompilationEventId);
        Assert.Equal(recompleted.CompilationEventId, reapproved.CompilationEventId);
        Assert.Equal(decisions[^1].Id, switched.CompilationEventId);
        var invalidation = Assert.IsType<JobQcChanged>(decisions[^1].Payload);
        Assert.Equal((outcome, nextOutcome, "approved", nextQc), (invalidation.CompilationBefore,
            invalidation.CompilationAfter, invalidation.QcBefore, invalidation.QcAfter));
        Assert.Equal(8, events.Count);

        var replay = new InMemoryEventStore();
        JobStatusSnapshot[] expected = [initial, completed, approved, pending, rejected, recompleted, reapproved, switched];
        for (var index = 0; index < events.Count; index++) {
            var item = events[index];
            await replay.AppendEvents(BindingStream(), new ExpectedStreamVersion(index - 1),
                [new(item.Id, item.Payload!, new())], default);
            var round = events[0].Id;
            Guid? changeId = index == 0 ? null : item.Id;
            var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { A.PackageId, A.PipelineId, A.WorkspaceId, round, changeId })));
            Assert.Equal(revision, expected[index].Revision);
            Assert.Equal(expected[index], Read(replay, A, 0));
        }
        Assert.True((await replay.LoadState<BindingState, BindingId>(Streams, new(BindingKey), true, default)).State.IsActive);
        await replay.TruncateStream(BindingStream(), new StreamTruncatePosition(0), ExpectedStreamVersion.Any, default);
        Assert.Throws<InvalidOperationException>(() => Read(replay, A, 0));

        (JobStatusSnapshot Status, bool Changed) Review(string action, string token, string? reason = null) =>
            store.ChangeJobQc(A, action, reason, token, reviewer, Streams, default);
    }

    [Theory]
    [InlineData("approve", false)]
    [InlineData("approve", true)]
    [InlineData("reject", false)]
    [InlineData("reject", true)]
    [InlineData("undoApproval", false)]
    [InlineData("undoApproval", true)]
    public async Task Qc_and_compilation_compare_the_same_revision_in_both_commit_orders(string action, bool qcFirst) {
        var store = new InMemoryEventStore();
        var position = await Bind(store);
        var current = Write(store, A, "done", Read(store, A, position).Revision).Status;
        if (action == "undoApproval") {
            current = store.ChangeJobQc(A, "approve", null, current.Revision, Actor, Streams, default).Status;
        }
        var eventsBefore = (await ReadBindingEvents(store)).Count;

        (JobStatusSnapshot Status, bool Changed) Review() =>
            store.ChangeJobQc(A, action, action == "reject" ? "Correct data" : null, current.Revision, Actor, Streams, default);
        (JobStatusSnapshot Status, bool Changed) Compile() => Write(store, A, "noUpdate", current.Revision);
        var winner = qcFirst ? Review() : Compile();
        Assert.True(winner.Changed);
        Assert.Equal("jobStatusRevisionConflict", Assert.Throws<JobStatusConflictException>(() => {
            _ = qcFirst ? Compile() : Review();
        }).Reason);
        Assert.Equal(winner.Status, Read(store, A, position));
        Assert.Equal(eventsBefore + 1, (await ReadBindingEvents(store)).Count);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            store.ChangeJobQc(A, "approve", null, winner.Status.Revision, Actor, Streams, canceled.Token));
        Assert.Equal(eventsBefore + 1, (await ReadBindingEvents(store)).Count);
        Assert.Equal(winner.Status, Read(store, A, position));
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("undoApproval")]
    public async Task Simultaneous_qc_and_compilation_writers_commit_once_while_a_sibling_can_write(string action) {
        var store = new InMemoryEventStore();
        var position = await Bind(store);
        var current = Write(store, A, "done", Read(store, A, position).Revision).Status;
        if (action == "undoApproval") {
            current = store.ChangeJobQc(A, "approve", null, current.Revision, Actor, Streams, default).Status;
        }
        var sibling = Write(store, B, "noUpdate", Read(store, B, position).Revision).Status;
        var count = (await ReadBindingEvents(store)).Count;
        var comments = new BindingCommandService(store);
        (await comments.Handle(new DispatcherCommands.AddBindingComment(BindingKey, Guid.NewGuid(), "Independent comment", Actor), default)).ThrowIfError();

        Assert.Equal(current, Read(store, A, position));
        Assert.Equal(sibling, Read(store, B, position));

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> Compete(Func<(JobStatusSnapshot Status, bool Changed)> operation) => Task.Run(async () => {
            await start.Task;
            try { return operation().Changed; }
            catch (JobStatusConflictException exception) when (exception.Reason == "jobStatusRevisionConflict") { return false; }
        });
        var compilation = Compete(() => Write(store, A, "noUpdate", current.Revision));
        var review = Compete(() => store.ChangeJobQc(A, action, action == "reject" ? "Correct data" : null,
            current.Revision, Actor, Streams, default));
        var independent = Compete(() => store.ChangeJobQc(B, "approve", null, sibling.Revision, Actor, Streams, default));
        start.SetResult();
        var results = await Task.WhenAll(compilation, review, independent).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotEqual(results[0], results[1]);
        Assert.True(results[2]);
        var approvedSibling = Read(store, B, position);
        Assert.Equal("approved", approvedSibling.Qc.Status);
        Assert.Equal(sibling.CompilationEventId, approvedSibling.CompilationEventId);
        Assert.Equal(count + 3, (await ReadBindingEvents(store)).Count);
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
