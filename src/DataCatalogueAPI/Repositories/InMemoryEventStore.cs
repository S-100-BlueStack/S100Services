using DataCatalague.Api.Domain.Events;
using Eventuous;
using Eventuous.Subscriptions;
using Eventuous.Subscriptions.Checkpoints;
using Eventuous.Subscriptions.Context;
using Eventuous.Subscriptions.Filters;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace DataCatalague.Api.Repositories
{
    /// <summary>
    /// In-memory event store implementation intended for development and testing.
    /// </summary>
    public sealed partial class InMemoryEventStore : IEventStore
    {
        private readonly object _gate = new();
        private readonly ConcurrentDictionary<StreamName, InMemoryStream> _storage = new();
        private readonly List<InMemoryAllStreamEvent> _global = [];
        private readonly Dictionary<string, HashSet<StreamName>> _packageBindingStreams = new(StringComparer.Ordinal);

        private readonly Dictionary<Guid, StreamName> _packageOperationStreams = [];
        private readonly Dictionary<Guid, StreamName> _bindingCommentStreams = [];

        public InMemoryEventStore() {
            ;
        }

        /// <inheritdoc />
        public Task<bool> StreamExists(StreamName streamName, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            lock (this._gate) {
                return Task.FromResult(this._storage.ContainsKey(streamName));
            }
        }

        /// <inheritdoc />
        public Task<AppendEventsResult> AppendEvents(
            StreamName stream,
            ExpectedStreamVersion expectedVersion,
            IReadOnlyCollection<NewStreamEvent> events,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(events);

            if (events.Count == 0) {
                throw new ArgumentException("At least one event must be appended.", nameof(events));
            }

            lock (this._gate) {
                var existing = this._storage.GetOrAdd(stream, static s => new InMemoryStream(s));
                return Task.FromResult(this.CommitToStream(stream, existing, expectedVersion, events));
            }
        }

        // The caller holds _gate across the stream append and publication to the global log.
        private AppendEventsResult CommitToStream(StreamName stream, InMemoryStream existing,
            ExpectedStreamVersion expectedVersion, IReadOnlyCollection<NewStreamEvent> events) {
            var appendedEvents = existing.AppendEvents(expectedVersion, events);
            foreach (var streamEvent in appendedEvents) {
                var position = (ulong)this._global.Count;
                existing.ProjectJobBinding(streamEvent, position);
                this.RecordCommittedEvent(stream, (string)stream, streamEvent, position);
            }
            return new AppendEventsResult((ulong)(this._global.Count - 1), existing.Version);
        }

        /// <inheritdoc />
        public Task<AppendEventsResult[]> AppendEvents(
            IReadOnlyCollection<NewStreamAppend> appends,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(appends);

            if (appends.Count == 0) {
                return Task.FromResult(Array.Empty<AppendEventsResult>());
            }

            lock (this._gate) {
                // All stream versions must match before any part of the batch is written.
                var versions = new Dictionary<StreamName, int>();
                foreach (var append in appends) {
                    if (append.Events.Count == 0) {
                        throw new ArgumentException("Each append must contain at least one event.", nameof(appends));
                    }
                    if (!versions.TryGetValue(append.StreamName, out var version)) {
                        version = this.FindStream(append.StreamName, false).Version;
                    }
                    if (append.ExpectedVersion != ExpectedStreamVersion.Any && append.ExpectedVersion.Value != version) {
                        throw new WrongVersion(append.ExpectedVersion, version);
                    }
                    versions[append.StreamName] = checked(version + append.Events.Count);
                }

                var results = new AppendEventsResult[appends.Count];
                var index = 0;
                foreach (var append in appends) {
                    var existing = this._storage.GetOrAdd(
                        append.StreamName,
                        static s => new InMemoryStream(s));

                    results[index++] = this.CommitToStream(append.StreamName, existing, append.ExpectedVersion, append.Events);
                }

                return Task.FromResult(results);
            }
        }

        private void RecordCommittedEvent(StreamName stream, string streamName, StreamEvent streamEvent, ulong globalPosition) {
            this._global.Add(new InMemoryAllStreamEvent(streamName, streamEvent, globalPosition));
            if (streamEvent.Payload is DispatcherEvents.V1.BindingCommentAdded comment) {
                // Index the stream identity, so lookup follows event-store retention.
                this._bindingCommentStreams[comment.OperationId] = stream;
            }
            if (streamEvent.Payload is PackagesEvents.V1.IPackageOperation operation) {
                this._packageOperationStreams[operation.OperationId] = stream;
            }
            var packageId = streamEvent.Payload switch {
                DispatcherEvents.V1.Binded bound => bound.PackageId,
                DispatcherEvents.V1.Unbound unbound => unbound.PackageId,
                DispatcherEvents.V1.JobStatusChanged change => change.PackageId,
                DispatcherEvents.V1.JobQcChanged change => change.PackageId,
                _ => null,
            };
            if (packageId is null) { return; }
            // Historical bindings remain discoverable after unbinding. Index stream identities,
            // not a second copy of the events, under the same lock as the committed append.
            if (!this._packageBindingStreams.TryGetValue(packageId, out var streams)) {
                streams = new HashSet<StreamName>();
                this._packageBindingStreams.Add(packageId, streams);
            }
            streams.Add(stream);
        }

        internal (StreamName Stream, StreamEvent Event)? ReadPackageOperation(Guid id, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            lock (this._gate) {
                if (!this._packageOperationStreams.TryGetValue(id, out var name) ||
                    !this._storage.TryGetValue(name, out var stream)) { return null; }
                var found = stream.FindPackageOperation(id);
                return found is { } retained ? (name, retained) : null;
            }
        }

        internal IReadOnlyList<StreamEvent>? ReadPackageStream(StreamName name, CancellationToken cancellationToken)
            => this.ReadPackageStream(name, cancellationToken, out _);

        internal IReadOnlyList<StreamEvent>? ReadPackageStream(
            StreamName name, CancellationToken cancellationToken, out Guid? initialSeverityId) {
            lock (this._gate) {
                cancellationToken.ThrowIfCancellationRequested();
                initialSeverityId = null;
                if (!this._storage.TryGetValue(name, out var stream)) { return null; }
                initialSeverityId = stream.GetInitialSeverityId();
                return stream.GetEvents(new StreamReadPosition(0), 0);
            }
        }

        internal IReadOnlyList<StreamEvent>? ReadPackageGeometryStream(
            StreamName name, CancellationToken token, out Guid? initialSeverityId, out int creationBatchSize) {
            lock (this._gate) {
                token.ThrowIfCancellationRequested();
                initialSeverityId = null;
                creationBatchSize = 0;
                if (!this._storage.TryGetValue(name, out var stream)) { return null; }
                initialSeverityId = stream.GetInitialSeverityId();
                creationBatchSize = stream.GetGeometryCreationBatchSize();
                return stream.GetEvents(new StreamReadPosition(0), 0);
            }
        }

        internal bool HasPackageGeometryHead(StreamName name, int version, Guid head, CancellationToken token) {
            lock (this._gate) {
                token.ThrowIfCancellationRequested();
                return this._storage.TryGetValue(name, out var stream) && stream.Version == version && stream.HasEditHead(head);
            }
        }

        internal int AppendPackageEdit(
            StreamName stream, ExpectedStreamVersion expectedVersion, Guid expectedHeadId,
            IReadOnlyCollection<NewStreamEvent> events, CancellationToken cancellationToken) {
            lock (this._gate) {
                cancellationToken.ThrowIfCancellationRequested();
                var current = this.FindStream(stream, false);
                // Version alone cannot guard against deletion/recreation or loss of the creation prefix.
                if (!current.HasEditHead(expectedHeadId)) {
                    throw new WrongVersion(expectedVersion, current.Version);
                }
                var version = checked(current.Version + events.Count);
                this.CommitToStream(stream, current, expectedVersion, events);
                return version;
            }
        }

        internal bool HasActiveBinding(string packageId, CancellationToken cancellationToken) {
            lock (this._gate) {
                if (!this._packageBindingStreams.TryGetValue(packageId, out var names)) { return false; }
                foreach (var name in names) {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (this._storage.TryGetValue(name, out var stream) && stream.IsActiveBinding(packageId, cancellationToken)) { return true; }
                }
                return false;
            }
        }

        internal DispatcherEvents.V1.BindingCommentAdded? ReadBindingComment(Guid operationId, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            lock (this._gate) {
                if (!this._bindingCommentStreams.TryGetValue(operationId, out var name) ||
                    !this._storage.TryGetValue(name, out var stream)) { return null; }

                return stream.FindBindingComment(operationId);
            }
        }

        internal readonly record struct BindingCommentStream(
            string PackageId, string PipelineId, string BindingId, StreamName PackageStream, StreamName BindingStream);

        internal bool?[] ReadBindingCommentAvailability(
            IReadOnlyList<BindingCommentStream> scopes, CancellationToken cancellationToken) {
            var result = new bool?[scopes.Count];
            lock (this._gate) {
                for (var index = 0; index < scopes.Count; index++) {
                    cancellationToken.ThrowIfCancellationRequested();
                    var scope = scopes[index];
                    if (this._storage.ContainsKey(scope.PackageStream) &&
                        this._storage.TryGetValue(scope.BindingStream, out var binding)) {
                        result[index] = binding.GetBindingCommentPresence(scope, cancellationToken);
                    }
                }
            }
            return result;
        }

        internal IReadOnlyList<StreamEvent>? ReadBindingCommentEvents(
            BindingCommentStream scope, CancellationToken cancellationToken) {
            lock (this._gate) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!this._storage.ContainsKey(scope.PackageStream) ||
                    !this._storage.TryGetValue(scope.BindingStream, out var binding)) { return null; }

                return binding.GetBindingCommentEvents(scope, cancellationToken);
            }
        }

        internal IReadOnlyList<StreamEvent>? ReadPackageEvents(string packageId, StreamName packageStream, CancellationToken cancellationToken)
            => this.ReadPackageEvents(packageId, packageStream, cancellationToken, out _);

        /// <summary>Captures the existing package and all its historical binding streams together.</summary>
        internal IReadOnlyList<StreamEvent>? ReadPackageEvents(
            string packageId, StreamName packageStream, CancellationToken cancellationToken, out Guid? initialSeverityId) {
            cancellationToken.ThrowIfCancellationRequested();
            lock (this._gate) {
                initialSeverityId = null;
                if (!this._storage.TryGetValue(packageStream, out var package)) { return null; }
                initialSeverityId = package.GetInitialSeverityId();
                var events = new List<StreamEvent>(package.GetEvents(new StreamReadPosition(0), 0));
                if (this._packageBindingStreams.TryGetValue(packageId, out var streams)) {
                    foreach (var stream in streams) {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (this._storage.TryGetValue(stream, out var binding)) {
                            // Only this package's binding events belong in the read snapshot.
                            events.AddRange(binding.GetEvents(new StreamReadPosition(0), 0).Where(item => item.Payload switch {
                                DispatcherEvents.V1.Binded bound => bound.PackageId == packageId,
                                DispatcherEvents.V1.Unbound unbound => unbound.PackageId == packageId,
                                DispatcherEvents.V1.BindingCommentAdded comment => comment.PackageId == packageId,
                                DispatcherEvents.V1.JobStatusChanged change => change.PackageId == packageId,
                                DispatcherEvents.V1.JobQcChanged change => change.PackageId == packageId,
                                _ => false,
                            }));
                        }
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                return events;
            }
        }

        /// <inheritdoc />
#pragma warning disable CS1998 // IEventReader requires IAsyncEnumerable; the in-memory snapshot is already available synchronously.
        public async IAsyncEnumerable<StreamEvent> ReadEvents(
            StreamName stream,
            StreamReadPosition start,
            int count,
            [EnumeratorCancellation] CancellationToken cancellationToken) {
            IReadOnlyList<StreamEvent> events;

            lock (this._gate) {
                events = this.FindStream(stream, true).GetEvents(start, count);
            }

            foreach (var streamEvent in events) {
                cancellationToken.ThrowIfCancellationRequested();
                yield return streamEvent;
            }
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<StreamEvent> ReadEventsBackwards(
            StreamName stream,
            StreamReadPosition start,
            int count,
            [EnumeratorCancellation] CancellationToken cancellationToken) {
            IReadOnlyList<StreamEvent> events;

            lock (this._gate) {
                events = this.FindStream(stream, true).GetEventsBackwards(start, count);
            }

            foreach (var streamEvent in events) {
                cancellationToken.ThrowIfCancellationRequested();
                yield return streamEvent;
            }
        }
#pragma warning restore CS1998

        /// <inheritdoc />
        public Task TruncateStream(
            StreamName stream,
            StreamTruncatePosition truncatePosition,
            ExpectedStreamVersion expectedVersion,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            lock (this._gate) {
                this.FindStream(stream, expectedVersion.ExistingStream)
                    .Truncate(expectedVersion, truncatePosition);
            }

            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task DeleteStream(
            StreamName stream,
            ExpectedStreamVersion expectedVersion,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            lock (this._gate) {
                var existing = this.FindStream(stream, expectedVersion.ExistingStream);
                existing.CheckVersion(expectedVersion);
                this._storage.TryRemove(stream, out _);
            }

            return Task.CompletedTask;
        }

        internal IReadOnlyList<InMemoryAllStreamEvent> ReadAll(
            ulong? afterPosition,
            int maxCount) {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);

            lock (this._gate) {
                var start = afterPosition.HasValue
                    ? checked((long)afterPosition.Value + 1)
                    : 0L;

                if (start >= this._global.Count) {
                    return [];
                }

                var count = Math.Min(maxCount, this._global.Count - (int)start);
                return this._global.GetRange((int)start, count);
            }
        }

        internal ulong? GetLastGlobalPosition() {
            lock (this._gate) {
                return this._global.Count == 0
                    ? null
                    : (ulong)(this._global.Count - 1);
            }
        }

        private InMemoryStream FindStream(StreamName stream, bool failIfNotFound)
            => !this._storage.TryGetValue(stream, out var existing)
                ? failIfNotFound
                    ? throw new StreamNotFound(stream)
                    : new InMemoryStream(stream)
                : existing;
    }

    internal sealed record InMemoryAllStreamEvent(
        string Stream,
        StreamEvent Event,
        ulong GlobalPosition);

    internal sealed record StoredEvent(StreamEvent Event, int Position, bool StartsAppend);

    internal sealed class InMemoryStream(StreamName name)
    {
        private readonly List<StoredEvent> _events = [];

        public int Version { get; private set; } = -1;

        public string Name { get; } = name;

        internal BindingJobProjection? JobBinding { get; private set; }
        internal bool JobBindingEvidenceMissing { get; private set; }

        internal void ProjectJobBinding(StreamEvent item, ulong position) {
            switch (item.Payload) {
                case DispatcherEvents.V1.Binded bound:
                    this.JobBinding = new(bound, item.Id, checked((int)(ulong)item.Revision), position);
                    this.JobBindingEvidenceMissing = false;
                    break;
                case DispatcherEvents.V1.Unbound unbound when this.JobBinding?.Matches(unbound.BindingId, unbound.PackageId, unbound.PipelineId) == true:
                    this.JobBinding = null;
                    break;
                case DispatcherEvents.V1.JobStatusChanged change:
                    this.JobBinding?.Record(item, change);
                    break;
                case DispatcherEvents.V1.JobQcChanged change:
                    this.JobBinding?.Record(item, change);
                    break;
            }
        }

        public void CheckVersion(ExpectedStreamVersion expectedVersion) {
            if (expectedVersion != ExpectedStreamVersion.Any &&
                expectedVersion.Value != this.Version) {
                throw new WrongVersion(expectedVersion, this.Version);
            }
        }

        public IReadOnlyList<StreamEvent> AppendEvents(
            ExpectedStreamVersion expectedVersion,
            IReadOnlyCollection<NewStreamEvent> events) {
            this.CheckVersion(expectedVersion);

            var appendedEvents = new List<StreamEvent>(events.Count);

            foreach (var newEvent in events) {
                var version = ++this.Version;
                var streamEvent = new StreamEvent(
                    newEvent.Id,
                    newEvent.Payload,
                    newEvent.Metadata,
                    "application/json",
                    version,
                    DateTime.UtcNow);

                this._events.Add(new StoredEvent(streamEvent, version, appendedEvents.Count == 0));
                appendedEvents.Add(streamEvent);
            }

            return appendedEvents;
        }

        // A later severity command may also occupy revision 1. Only a severity event
        // committed with creation is evidence of an original severity.
        public Guid? GetInitialSeverityId() =>
            this._events.Count >= 2 &&
            this._events[0] is { Position: 0, Event.Payload: PackagesEvents.V1.PackageCreated } &&
            this._events[1] is { Position: 1, StartsAppend: false, Event.Payload: PackagesEvents.V1.SeverityUpdated { EditOperationId: null } }
                ? this._events[1].Event.Id : null;

        public int GetGeometryCreationBatchSize() {
            if (this.GetInitialSeverityId() is null || !this._events[0].StartsAppend) { return 0; }
            if (this._events.Count == 2 || this._events[2].StartsAppend) { return 2; }
            return this._events[2] is { Position: 2, Event.Payload: PackagesEvents.V1.DetailedGeometryAdded } &&
                (this._events.Count == 3 || this._events[3].StartsAppend) ? 3 : 0;
        }

        public bool HasEditHead(Guid eventId) =>
            this.GetInitialSeverityId() is not null && this._events[^1].Event.Id == eventId;

        public StreamEvent? FindPackageOperation(Guid id) {
            for (var index = this._events.Count - 1; index >= 0; index--) {
                var item = this._events[index].Event;
                if (item.Payload is PackagesEvents.V1.IPackageOperation operation && operation.OperationId == id) { return item; }
            }
            return null;
        }

        public bool IsActiveBinding(string packageId, CancellationToken cancellationToken) {
            for (var index = this._events.Count - 1; index >= 0; index--) {
                cancellationToken.ThrowIfCancellationRequested();
                switch (this._events[index].Event.Payload) {
                    case DispatcherEvents.V1.Binded bound when bound.PackageId == packageId: return true;
                    case DispatcherEvents.V1.Unbound unbound when unbound.PackageId == packageId: return false;
                }
            }
            return false;
        }

        public DispatcherEvents.V1.BindingCommentAdded? FindBindingComment(Guid operationId)
            => this._events.Select(item => item.Event.Payload).OfType<DispatcherEvents.V1.BindingCommentAdded>()
                .FirstOrDefault(comment => comment.OperationId == operationId);

        internal bool? GetBindingCommentPresence(
            InMemoryEventStore.BindingCommentStream scope, CancellationToken cancellationToken) {
            bool? present = null;
            for (var index = this._events.Count - 1; index >= 0; index--) {
                cancellationToken.ThrowIfCancellationRequested();
                var payload = this._events[index].Event.Payload;
                if (!MatchesBinding(payload, scope)) { continue; }
                if (payload is DispatcherEvents.V1.BindingCommentAdded) { return true; }
                present = false;
            }
            return present;
        }

        internal IReadOnlyList<StreamEvent>? GetBindingCommentEvents(
            InMemoryEventStore.BindingCommentStream scope, CancellationToken cancellationToken) {
            List<StreamEvent>? events = null;
            foreach (var stored in this._events) {
                cancellationToken.ThrowIfCancellationRequested();
                var payload = stored.Event.Payload;
                if (!MatchesBinding(payload, scope)) { continue; }
                events ??= [];
                if (payload is DispatcherEvents.V1.BindingCommentAdded) { events.Add(stored.Event); }
            }
            return events;
        }

        private static bool MatchesBinding(object? payload, InMemoryEventStore.BindingCommentStream scope) {
            // The stream name alone does not prove the exact pair after truncation or a key collision.
            return payload switch {
                DispatcherEvents.V1.Binded item => Matches(item.BindingId, item.PackageId, item.PipelineId),
                DispatcherEvents.V1.Unbound item => Matches(item.BindingId, item.PackageId, item.PipelineId),
                DispatcherEvents.V1.BindingCommentAdded item => Matches(item.BindingId, item.PackageId, item.PipelineId),
                _ => false,
            };

            bool Matches(string bindingId, string packageId, string pipelineId)
                => bindingId == scope.BindingId && packageId == scope.PackageId && pipelineId == scope.PipelineId;
        }

        public IReadOnlyList<StreamEvent> GetEvents(StreamReadPosition from, int count) {
            IEnumerable<StoredEvent> selected = this._events
                .SkipWhile(x => x.Position < from.Value);

            if (count > 0) {
                selected = selected.Take(count);
            }

            return selected
                .Select(x => x.Event with { Revision = x.Position })
                .ToArray();
        }

        public IReadOnlyList<StreamEvent> GetEventsBackwards(StreamReadPosition from, int count) {
            if (count <= 0 || this._events.Count == 0) {
                return [];
            }

            var requestedPosition = from.Value;
            var position = requestedPosition >= this._events.Count
                ? this._events.Count - 1
                : (int)requestedPosition;

            var result = new List<StreamEvent>(Math.Min(count, position + 1));

            while (count-- > 0 && position >= 0) {
                result.Add(this._events[position--].Event);
            }

            return result;
        }

        public void Truncate(
            ExpectedStreamVersion version,
            StreamTruncatePosition position) {
            this.CheckVersion(version);
            this._events.RemoveAll(x => x.Position <= position.Value);
            // Truncation removes a prefix. A retained current bind still covers every
            // status in its projection; if the bind is gone there is no provable round.
            if (this.JobBinding is { } binding && binding.Revision <= position.Value) {
                this.JobBinding = null;
                this.JobBindingEvidenceMissing = true;
            }
        }
    }

    public sealed class WrongVersion(
        ExpectedStreamVersion expected,
        int actual)
        : Exception($"Wrong stream version. Expected {expected.Value}, actual {actual}");

    /// <summary>
    /// Existing single-checkpoint implementation retained for compatibility.
    /// Prefer <see cref="InMemoryCheckpointStore"/> when more than one subscription can be registered.
    /// </summary>
    public sealed class NoOpCheckpointStore(ulong? start = null) : ICheckpointStore
    {
        private Checkpoint _start = new(string.Empty, start);

        public ValueTask<Checkpoint> GetLastCheckpoint(
            string checkpointId,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(this._start with { Id = checkpointId });
        }

        public ValueTask<Checkpoint> StoreCheckpoint(
            Checkpoint checkpoint,
            bool force,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            this._start = checkpoint;
            CheckpointStored?.Invoke(this, checkpoint);

            return ValueTask.FromResult(checkpoint);
        }

        public event EventHandler<Checkpoint>? CheckpointStored;
    }
}

namespace DataCatalague.Api.Repositories
{
    public sealed record InMemoryAllStreamSubscriptionOptions : SubscriptionWithCheckpointOptions
    {
        /// <summary>
        /// Maximum number of messages that Eventuous can process concurrently.
        /// </summary>
        public int ConcurrencyLimit { get; set; } = 1;

        /// <summary>
        /// Maximum number of events read from the global in-memory log per poll.
        /// </summary>
        public int BatchSize { get; set; } = 100;

        /// <summary>
        /// Delay used when no new events are available.
        /// </summary>
        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(50);
    }
}

namespace DataCatalague.Api.Repositories
{
    /// <summary>
    /// Stores checkpoints independently for each subscription for the lifetime of the process.
    /// </summary>
    public sealed class InMemoryCheckpointStore : ICheckpointStore
    {
        private readonly ConcurrentDictionary<string, Checkpoint> _checkpoints = new();
        private readonly ulong? _startPosition;

        public InMemoryCheckpointStore(ulong? startPosition = null) {
            this._startPosition = startPosition;
        }

        public ValueTask<Checkpoint> GetLastCheckpoint(
            string checkpointId,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            var checkpoint = this._checkpoints.TryGetValue(checkpointId, out var existing)
                ? existing
                : new Checkpoint(checkpointId, this._startPosition);

            return ValueTask.FromResult(checkpoint);
        }

        public ValueTask<Checkpoint> StoreCheckpoint(
            Checkpoint checkpoint,
            bool force,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            this._checkpoints[checkpoint.Id] = checkpoint;
            CheckpointStored?.Invoke(this, checkpoint);

            return ValueTask.FromResult(checkpoint);
        }

        public event EventHandler<Checkpoint>? CheckpointStored;
    }
}

namespace DataCatalague.Api.Repositories
{
    public sealed class InMemoryAllStreamSubscription
        : EventSubscriptionWithCheckpoint<InMemoryAllStreamSubscriptionOptions>
    {
        private readonly InMemoryEventStore _eventStore;
        private readonly IEventSerializer _eventSerializer;
        private readonly ConcurrentDictionary<Type, string> _eventTypes = new();

        public InMemoryAllStreamSubscription(
            InMemoryEventStore eventStore,
            InMemoryAllStreamSubscriptionOptions options,
            ICheckpointStore checkpointStore,
            ConsumePipe consumePipe,
            ILoggerFactory? loggerFactory = null,
            IEventSerializer? eventSerializer = null,
            IMetadataSerializer? metadataSerializer = null)
            : base(
                options,
                checkpointStore,
                consumePipe,
                options.ConcurrencyLimit,
                SubscriptionKind.All,
                loggerFactory,
                eventSerializer,
                metadataSerializer) {
            this._eventStore = eventStore;
            this._eventSerializer = eventSerializer ?? EventSerializer.Default;
        }

        protected override async ValueTask Connect(SubscriptionRun run) {
            this.ValidateOptions();

            var checkpoint = await this.GetCheckpoint(run).ConfigureAwait(false);
            var position = checkpoint.Position;

            if (position is null && this.Options.StartFrom == InitialPosition.Latest) {
                position = this._eventStore.GetLastGlobalPosition();

                if (position.HasValue) {
                    await this.CheckpointStore.StoreCheckpoint(
                            new Checkpoint(this.SubscriptionId, position),
                            true,
                            run.Token)
                        .ConfigureAwait(false);
                }
            }

            var pumping = Task.Run(
                async () => {
                    try {
                        await this.Poll(position, run).ConfigureAwait(false);
                    }
                    catch (Exception) when (run.Token.IsCancellationRequested) {
                        // The subscription run requested shutdown; this is not a transport failure.
                    }
                    catch (Exception exception) {
                        run.Fail(DropReason.ServerError, exception);
                    }
                },
                CancellationToken.None);

            // Waiting for the pump during disconnect prevents a replacement run from
            // reading while the previous run is still dispatching messages.
            run.OnDisconnect(_ => new ValueTask(pumping));
        }

        private async Task Poll(
            ulong? position,
            SubscriptionRun run) {
            while (!run.Token.IsCancellationRequested) {
                var events = this._eventStore.ReadAll(position, this.Options.BatchSize);

                if (events.Count == 0) {
                    await Task.Delay(this.Options.PollInterval, run.Token)
                        .ConfigureAwait(false);

                    continue;
                }

                foreach (var storedEvent in events) {
                    run.Token.ThrowIfCancellationRequested();

                    var context = this.CreateContext(storedEvent, run);

                    await this.HandleInternal(run, context)
                        .ConfigureAwait(false);

                    position = storedEvent.GlobalPosition;
                }
            }
        }

        private MessageConsumeContext CreateContext(
            InMemoryAllStreamEvent storedEvent,
            SubscriptionRun run) {
            var streamEvent = storedEvent.Event;
            var payload = streamEvent.Payload
                ?? throw new InvalidOperationException(
                    $"Event {streamEvent.Id} in stream '{storedEvent.Stream}' has no payload.");

            return new MessageConsumeContext(
                streamEvent.Id.ToString(),
                this.GetEventType(payload),
                streamEvent.ContentType,
                storedEvent.Stream,
                (ulong)streamEvent.Revision,
                (ulong)streamEvent.Revision,
                storedEvent.GlobalPosition,
                run.NextSequence(),
                streamEvent.Created,
                payload,
                streamEvent.Metadata,
                this.SubscriptionId,
                run.Token);
        }

        private string GetEventType(object payload)
            => this._eventTypes.GetOrAdd(
                payload.GetType(),
                _ => this._eventSerializer.SerializeEvent(payload).EventType);

        private void ValidateOptions() {
            ArgumentOutOfRangeException.ThrowIfLessThan(this.Options.ConcurrencyLimit, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(this.Options.BatchSize, 1);

            if (this.Options.PollInterval <= TimeSpan.Zero) {
                throw new ArgumentOutOfRangeException(
                    nameof(this.Options.PollInterval),
                    this.Options.PollInterval,
                    "Poll interval must be greater than zero.");
            }
        }
    }
}