using System.Globalization;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Events;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalague.Api.Services;

/// <summary>Projects committed package and binding events without exposing their raw payloads.</summary>
public sealed class PackageHistoryService(InMemoryEventStore store, StreamNameMap streams, IPipelineRepository pipelines)
{
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 100;

    private sealed record ProjectedEvent(StreamEvent Event, PackageHistoryEventResponse History, object? PreviousDescriptionSource);

    public async Task<PackageHistoryResponse?> GetAsync(string packageId, Guid? before, int pageSize,
        CancellationToken cancellationToken, int contractVersion = 1) {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaximumPageSize);
        if (contractVersion is not (1 or 2 or 3 or 4 or 5)) { throw new ArgumentOutOfRangeException(nameof(contractVersion)); }
        var events = store.ReadPackageEvents(packageId, streams.GetStreamName(new PackageId(packageId)), cancellationToken, out var initialSeverityId);
        if (events is null || !events.Any(item => item.Payload is PackagesEvents.V1.PackageCreated created && created.PackageId == packageId)) { return null; }

        if (contractVersion < 5 && events.Any(item => item.Payload is DispatcherEvents.V1.JobQcChanged change && change.PackageId == packageId)) {
            throw new PackageHistoryUpgradeException(5);
        }
        if (contractVersion < 4 && events.Any(item => item.Payload is DispatcherEvents.V1.JobStatusChanged change && change.PackageId == packageId)) {
            throw new PackageHistoryUpgradeException(4);
        }

        // Domain timestamps reflect the operation order even when creation and automatic
        // binding streams are committed in a different order within one atomic append.
        var ordered = Project(events, packageId, initialSeverityId, cancellationToken)
            .OrderByDescending(item => item.History.OccurredAtUtc)
            .ThenByDescending(item => (ulong)item.Event.Revision)
            .ThenByDescending(item => item.History.Id)
            .ToArray();
        var offset = 0;
        if (before.HasValue) {
            var cursorIndex = Array.FindIndex(ordered, item => item.History.Id == before.Value);
            if (cursorIndex < 0) { throw new InvalidDataException("History continuation does not belong to the current Package history. Reload history."); }
            offset = cursorIndex + 1;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (contractVersion == 1 && ordered.Any(item => item.Event.Payload is DescriptionsUpdated)) {
            throw new PackageHistoryUpgradeException();
        }

        // Check and materialize only the selected page. Adjacent events can share a snapshot,
        // which needs just one bounds check even when it occurs on both sides of a change.
        var validated = new HashSet<IReadOnlyList<PackageDescription>>(ReferenceEqualityComparer.Instance);
        var page = ordered.Skip(offset).Take(pageSize)
            .Select(item => {
                var response = WithDescriptionChange(item, validated, cancellationToken);
                if (contractVersion < 3 || item.Event.Payload is not GeometryReplaced { GeometryChange: { } evidence }) {
                    return response;
                }
                if (!evidence.IsValid()) { throw new PackageHistoryGeometryException(); }
                return response with { GeometryChange = evidence };
            }).ToArray();
        if (page.Any(item => item.PipelineId is not null)) {
            var current = (await pipelines.GetPipelinesAsync(cancellationToken))
                .ToDictionary(item => item.Id!.Value, StringComparer.Ordinal);
            page = page.Select(item => {
                if (item.PipelineId is null || !current.TryGetValue(item.PipelineId, out var pipeline)) { return item; }
                var response = item with { PipelineName = pipeline.DisplayName };
                var workspaceId = item.JobStatusChange?.WorkspaceId ?? item.JobQcChange?.WorkspaceId;
                if (workspaceId is null) { return response; }
                var workspace = pipeline.Workspaces.FirstOrDefault(candidate => candidate.Id == workspaceId);
                if (workspace is null) { return response; }
                return item.JobStatusChange is { } status
                    ? response with { JobStatusChange = status with { WorkspaceName = workspace.DisplayName } }
                    : response with { JobQcChange = item.JobQcChange! with { WorkspaceName = workspace.DisplayName } };
            }).ToArray();
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new PackageHistoryResponse(packageId, page, offset + page.Length < ordered.Length ? page[^1].Id : null) {
            ContractVersion = contractVersion == 1 ? null : contractVersion,
        };
    }

    /// <summary>Resolves the actor of an actual history event; no caller-provided account is trusted.</summary>
    public PackageHistoryEventResponse? FindEvent(string packageId, Guid eventId, CancellationToken cancellationToken) {
        var events = store.ReadPackageEvents(packageId, streams.GetStreamName(new PackageId(packageId)), cancellationToken);
        if (events is null || !events.Any(item => item.Payload is PackagesEvents.V1.PackageCreated created && created.PackageId == packageId)) { return null; }
        foreach (var item in events) {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Id == eventId) { return Map(item, packageId); }
        }
        return null;
    }

    private static IEnumerable<ProjectedEvent> Project(
        IReadOnlyList<StreamEvent> events, string packageId, Guid? initialSeverityId, CancellationToken token) {
        PackageMetaData? metadata = null;
        string? severity = null;
        var metadataKnown = false;
        var severityKnown = false;
        object? lastDescriptionSource = null;
        ulong nextPackageRevision = 0;

        // The store returns package events in revision order before adding retained binding streams.
        // Derive prior values in that order, independently of sorting and cursor pagination.
        foreach (var item in events) {
            token.ThrowIfCancellationRequested();
            if (item.Payload is not (DispatcherEvents.V1.Binded or DispatcherEvents.V1.Unbound or DispatcherEvents.V1.BindingCommentAdded or DispatcherEvents.V1.JobStatusChanged or DispatcherEvents.V1.JobQcChanged)) {
                if ((ulong)item.Revision != nextPackageRevision ||
                    item.Payload is not (PackageCreated or MetadataUpdated or SeverityUpdated or PackageDiscarded
                        or PackageReopened or GeometryReplaced or DetailedGeometryAdded or DescriptionsUpdated)) {
                    lastDescriptionSource = null;
                }
                nextPackageRevision = (ulong)item.Revision + 1;
            }

            var entry = Map(item, packageId);
            if (entry is null) { continue; }

            var previousDescriptionSource = lastDescriptionSource;
            switch (item.Payload) {
                case PackageCreated created:
                    metadata = created.MetaData;
                    metadataKnown = true;
                    severity = null;
                    severityKnown = false;
                    lastDescriptionSource = (ulong)item.Revision == 0 ? created : null;
                    break;
                case DescriptionsUpdated updated:
                    lastDescriptionSource = updated;
                    break;
                case MetadataUpdated update:
                    var current = PackageMetadataEdit.Apply(metadata, update);
                    entry = entry with {
                        Changes = PackageMetadataEdit.Fields
                            .Where(field => field != PackageMetadataEdit.Severity && update.Changes.ContainsKey(field))
                            .Select(field => new PackageHistoryFieldChangeResponse(field, metadataKnown,
                                PackageMetadataEdit.Value(metadata, field), PackageMetadataEdit.Value(current, field)))
                            .Where(change => !change.PreviousValueAvailable || change.Before != change.After)
                            .ToArray()
                    };
                    metadata = current;
                    break;
                case SeverityUpdated:
                    if (item.Id != initialSeverityId && (!severityKnown || severity != entry.Severity)) {
                        entry = entry with {
                            Changes = [new(PackageMetadataEdit.Severity, severityKnown, severity, entry.Severity)]
                        };
                    }
                    severity = entry.Severity;
                    severityKnown = true;
                    break;
            }

            yield return new ProjectedEvent(item, entry, item.Payload is DescriptionsUpdated ? previousDescriptionSource : null);
        }
    }

    private static PackageHistoryEventResponse WithDescriptionChange(ProjectedEvent item,
        HashSet<IReadOnlyList<PackageDescription>> validated, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (item.Event.Payload is not DescriptionsUpdated updated) { return item.History; }

        var source = item.PreviousDescriptionSource;
        var before = source switch {
            PackageCreated created => created.Descriptions,
            DescriptionsUpdated previous => previous.Descriptions,
            _ => null,
        };
        if (updated.Descriptions is not { } after || updated.EditOperationId == Guid.Empty ||
            (source is DescriptionsUpdated && before is null)) {
            throw new PackageHistoryDescriptionException();
        }
        Validate(before);
        Validate(after);
        // Creation used a mutable array. Keep that preimage private to the retained event.
        if (before is PackageDescription[] creationEntries) { before = Array.AsReadOnly(creationEntries.ToArray()); }
        return item.History with { DescriptionChange = new(source is not null, before, after) };

        void Validate(IReadOnlyList<PackageDescription>? entries) {
            if (entries is not null && validated.Add(entries) &&
                PackageDescriptionEdit.Inspect(entries, token) != PackageDescriptionEdit.SnapshotStatus.Valid) {
                throw new PackageHistoryDescriptionException();
            }
        }
    }

    private static PackageHistoryEventResponse? Map(StreamEvent item, string packageId) {
        // The original committed event is authoritative; the current request identity
        // and current Workspace ownership must never be used to fill missing actors.
        PackageHistoryEventResponse Entry(string type, DateTimeOffset utc, string? actor, string? pipelineId = null, string? severity = null, string? commentText = null)
            => new(item.Id, type, utc.ToUniversalTime(), actor, pipelineId, null, severity, commentText);

        return item.Payload switch {
            PackagesEvents.V1.PackageCreated created when created.PackageId == packageId => Entry("packageCreated", created.UTC, created.Actor),
            DescriptionsUpdated updated => Entry("descriptionsUpdated", updated.UTC, updated.Actor) with { EditOperationId = updated.EditOperationId },
            MetadataUpdated updated => Entry("metadataUpdated", updated.UTC, updated.Actor) with { EditOperationId = updated.EditOperationId },
            SeverityUpdated updated => Entry("severityUpdated", updated.UTC, updated.Actor, severity: updated.Severity.ToString(CultureInfo.InvariantCulture))
                with { EditOperationId = updated.EditOperationId },
            PackagesEvents.V1.DetailedGeometryAdded added => Entry("detailedGeometryAdded", added.UTC, added.Actor),
            PackagesEvents.V1.GeometryReplaced replaced => Entry("geometryReplaced", replaced.UTC, replaced.Actor),
            PackagesEvents.V1.PackageDiscarded discarded => Entry("packageDiscarded", discarded.UTC, discarded.Actor, commentText: discarded.Reason) with { OperationId = discarded.OperationId },
            PackagesEvents.V1.PackageReopened reopened => Entry("packageReopened", reopened.UTC, reopened.Actor) with { OperationId = reopened.OperationId },
            DispatcherEvents.V1.Binded bound when bound.PackageId == packageId => Entry("pipelineAssigned", bound.UTC, bound.Actor, bound.PipelineId),
            DispatcherEvents.V1.Unbound unbound when unbound.PackageId == packageId => Entry("pipelineUnassigned", unbound.UTC, unbound.Actor, unbound.PipelineId),
            DispatcherEvents.V1.BindingCommentAdded comment when comment.PackageId == packageId
                => Entry("bindingCommentAdded", comment.UTC, comment.Actor, comment.PipelineId, commentText: comment.Text),
            DispatcherEvents.V1.JobStatusChanged change when change.PackageId == packageId
                => Entry("jobStatusChanged", change.UTC, change.Actor, change.PipelineId) with {
                    JobStatusChange = new(change.WorkspaceId, change.AssignmentRoundId, change.Before, change.After),
                },
            DispatcherEvents.V1.JobQcChanged change when change.PackageId == packageId
                => Entry("jobQcChanged", change.UTC, change.Actor, change.PipelineId) with {
                    JobQcChange = new(change.WorkspaceId, change.AssignmentRoundId, change.Action, change.CompilationBefore,
                        change.CompilationAfter, change.QcBefore, change.QcAfter, change.Reason),
                },
            _ => null,
        };
    }
}

internal sealed class PackageHistoryUpgradeException(int requiredVersion = 2)
    : Exception($"The requested History contract cannot represent all retained events. Use contractVersion={requiredVersion}.") { }

internal sealed class PackageHistoryGeometryException : Exception { }

internal sealed class PackageHistoryDescriptionException()
    : Exception("The retained description history could not be represented.") { }
