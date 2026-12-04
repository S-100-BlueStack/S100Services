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

    public async Task<PackageHistoryResponse?> GetAsync(string packageId, Guid? before, int pageSize, CancellationToken cancellationToken) {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaximumPageSize);
        var events = store.ReadPackageEvents(packageId, streams.GetStreamName(new PackageId(packageId)), cancellationToken, out var initialSeverityId);
        if (events is null || !events.Any(item => item.Payload is PackagesEvents.V1.PackageCreated created && created.PackageId == packageId)) { return null; }

        // Domain timestamps reflect the operation order even when creation and automatic
        // binding streams are committed in a different order within one atomic append.
        var ordered = Project(events, packageId, initialSeverityId, cancellationToken)
            .OrderByDescending(item => item.History.OccurredAtUtc)
            .ThenByDescending(item => (ulong)item.Event.Revision)
            .ThenByDescending(item => item.History.Id)
            .Select(item => item.History).ToArray();
        var offset = 0;
        if (before.HasValue) {
            var cursorIndex = Array.FindIndex(ordered, item => item.Id == before.Value);
            if (cursorIndex < 0) { throw new InvalidDataException("History continuation does not belong to the current Package history. Reload history."); }
            offset = cursorIndex + 1;
        }
        var page = ordered.Skip(offset).Take(pageSize).ToArray();
        if (page.Any(item => item.PipelineId is not null)) {
            var names = (await pipelines.GetPipelinesAsync(cancellationToken)).ToDictionary(item => item.Id!.Value, item => item.DisplayName, StringComparer.Ordinal);
            page = page.Select(item => item.PipelineId is not null && names.TryGetValue(item.PipelineId, out var name)
                ? item with { PipelineName = name } : item).ToArray();
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new PackageHistoryResponse(packageId, page, offset + page.Length < ordered.Length ? page[^1].Id : null);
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

    private static IEnumerable<(StreamEvent Event, PackageHistoryEventResponse History)> Project(
        IReadOnlyList<StreamEvent> events, string packageId, Guid? initialSeverityId, CancellationToken token) {
        PackageMetaData? metadata = null;
        string? severity = null;
        var metadataKnown = false;
        var severityKnown = false;

        // The store returns package events in revision order before adding retained binding streams.
        // Derive prior values in that order, independently of sorting and cursor pagination.
        foreach (var item in events) {
            token.ThrowIfCancellationRequested();
            var entry = Map(item, packageId);
            if (entry is null) { continue; }

            switch (item.Payload) {
                case PackageCreated created:
                    metadata = created.MetaData;
                    metadataKnown = true;
                    severity = null;
                    severityKnown = false;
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

            yield return (item, entry);
        }
    }

    private static PackageHistoryEventResponse? Map(StreamEvent item, string packageId) {
        // The original committed event is authoritative; the current request identity
        // and current Workspace ownership must never be used to fill missing actors.
        PackageHistoryEventResponse Entry(string type, DateTimeOffset utc, string? actor, string? pipelineId = null, string? severity = null, string? commentText = null)
            => new(item.Id, type, utc.ToUniversalTime(), actor, pipelineId, null, severity, commentText);

        return item.Payload switch {
            PackagesEvents.V1.PackageCreated created when created.PackageId == packageId => Entry("packageCreated", created.UTC, created.Actor),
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
            _ => null,
        };
    }
}
