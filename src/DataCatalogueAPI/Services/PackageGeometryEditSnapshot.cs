using DataCatalague.Api.Domain;
using DataCatalague.Api.Repositories;
using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalague.Api.Services;

internal sealed record PackageGeometryEditSnapshot(PackageState State, PackageState? Original, int Version, Guid Head, string? Revision)
{
    internal static PackageGeometryEditSnapshot? Read(InMemoryEventStore store, StreamName stream, string id, CancellationToken token) {
        var events = store.ReadPackageGeometryStream(stream, token, out var initialSeverityId, out var creationBatchSize);
        if (events is null) { return null; }
        if (events.Count == 0) { throw new PackageGeometryEditException("geometryPersistenceFailed", 500); }

        var complete = initialSeverityId.HasValue && events[0].Payload is PackageCreated created && created.PackageId == id;
        var state = new PackageState();
        PackageState? original = null;
        for (var index = 0; index < events.Count; index++) {
            token.ThrowIfCancellationRequested();
            var item = events[index];
            if ((ulong)item.Revision != (ulong)index || index != 0 && item.Payload is PackageCreated ||
                item.Payload is not (PackageCreated or MetadataUpdated or SeverityUpdated or PackageDiscarded or PackageReopened
                    or GeometryReplaced or DetailedGeometryAdded or DescriptionsUpdated)) { complete = false; }
            if (item.Payload is { } payload) { state = state.When(payload); }
            if (index + 1 == creationBatchSize) { original = state; }
        }
        if (state.Id?.Value != id) { throw new PackageGeometryEditException("geometryPersistenceFailed", 500); }
        var head = events[^1];
        var version = checked((int)(ulong)head.Revision);
        return new(state, complete ? original : null, version, head.Id,
            complete ? PackageEditorService.Revision(id, version, head.Id) : null);
    }
}
