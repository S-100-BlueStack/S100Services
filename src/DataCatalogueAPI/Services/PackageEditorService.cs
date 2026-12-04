using System.Security.Cryptography;
using System.Text;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalague.Api.Services;

/// <summary>Reads and conditionally edits metadata on one authoritative Package stream.</summary>
public sealed class PackageEditorService(InMemoryEventStore store, StreamNameMap streams)
{
    internal sealed record Snapshot(PackageState State, PackageEditContextResponse Context);
    private sealed record EditSnapshot(
        Snapshot View, int Version, Guid HeadId, PackageCreated? Creation, SeverityUpdated? InitialSeverity);

    internal Snapshot? Read(string id, CancellationToken token) =>
        this.ReadSnapshot(id, streams.GetStreamName(new PackageId(id)), token)?.View;

    internal Snapshot? Edit(string id, PackageEditRequest request, string actor, CancellationToken token) {
        var stream = streams.GetStreamName(new PackageId(id));
        var snapshot = this.ReadSnapshot(id, stream, token);
        if (snapshot is null) { return null; }

        var (state, context) = snapshot.View;
        if (context.ReadOnlyReason is { } reason) {
            throw new PackageEditConflictException(reason, "The Package is read-only for metadata and Severity edits.");
        }
        if (!string.Equals(request.ExpectedRevision, context.EditRevision, StringComparison.Ordinal)) {
            throw new PackageEditConflictException("staleRevision", "The Package changed. Reload before editing.");
        }

        Dictionary<string, string?> changed = new(StringComparer.Ordinal);
        foreach (var (field, value) in request.MetaData.Changes) {
            if (!context.EditableFields.Contains(field) ||
                (field == PackageMetadataEdit.Title && state.Category?.Value != "GeneralSubmission" && value is null)) {
                throw new PackageEditValidationException("This metadata field or value is prohibited for the Package category.");
            }
            if (!string.Equals(PackageMetadataEdit.Value(state.MetaData, field), value, StringComparison.Ordinal)) {
                changed.Add(field, value);
            }
        }

        var severityChange = request.SeverityChange is { } severity && severity != state.Severity
            ? severity : (ulong?)null;
        token.ThrowIfCancellationRequested();
        // A no-op is linearized at the same stream read used for the revision check.
        if (changed.Count == 0 && severityChange is null) { return snapshot.View; }

        var operation = Guid.NewGuid();
        var utc = DateTimeOffset.UtcNow;
        var events = new List<NewStreamEvent>(2);
        if (changed.Count > 0) {
            events.Add(new NewStreamEvent(Guid.NewGuid(), new MetadataUpdated(changed, utc, actor, operation), new()));
        }
        if (severityChange is { } newSeverity) {
            events.Add(new NewStreamEvent(Guid.NewGuid(), new SeverityUpdated(newSeverity, utc, actor) { EditOperationId = operation }, new()));
        }

        int committedVersion;
        try {
            committedVersion = store.AppendPackageEdit(stream, new ExpectedStreamVersion(snapshot.Version), snapshot.HeadId, events, token);
        }
        catch (WrongVersion) {
            throw new PackageEditConflictException("staleRevision", "The Package changed. Reload before editing.");
        }

        // Fold the batch acknowledged by the append. A fresh read may already include
        // another writer's operation, and the subscription may still show older state.
        foreach (var item in events) {
            var payload = item.Payload
                ?? throw new InvalidOperationException("The committed Package edit event has no payload.");
            state = state.When(payload);
        }
        var revision = Revision(id, committedVersion, events[^1].Id);
        return new Snapshot(state, BuildContext(state, snapshot.Creation, snapshot.InitialSeverity, revision));
    }

    private EditSnapshot? ReadSnapshot(string id, StreamName stream, CancellationToken token) {
        var events = store.ReadPackageStream(stream, token, out var initialSeverityId);
        if (events is null) { return null; }
        if (events.Count == 0) { throw UnavailableOriginal(); }

        var creation = (ulong)events[0].Revision == 0 && events[0].Payload is PackageCreated created && created.PackageId == id
            ? created : null;
        var initialSeverity = initialSeverityId.HasValue ? events[1].Payload as SeverityUpdated : null;
        var complete = creation is not null && initialSeverity is not null;
        var state = new PackageState();
        for (var index = 0; index < events.Count; index++) {
            token.ThrowIfCancellationRequested();
            var item = events[index];
            if ((ulong)item.Revision != (ulong)index || (index != 0 && item.Payload is PackageCreated) ||
                item.Payload is not (PackageCreated or MetadataUpdated or SeverityUpdated or PackageDiscarded or PackageReopened
                    or GeometryReplaced or DetailedGeometryAdded)) {
                complete = false;
            }
            if (item.Payload is { } payload) { state = state.When(payload); }
        }
        if (state.Id?.Value != id) { throw UnavailableOriginal(); }

        var head = events[^1];
        var version = checked((int)(ulong)head.Revision);
        var revision = complete ? Revision(id, version, head.Id) : null;
        return new EditSnapshot(new Snapshot(state, BuildContext(state, creation, initialSeverity, revision)),
            version, head.Id, creation, initialSeverity);
    }

    private static PackageEditContextResponse BuildContext(
        PackageState state, PackageCreated? creation, SeverityUpdated? initialSeverity, string? revision) {
        var reason = PackageMetadataEdit.ReadOnlyReason(state, revision is not null);
        IReadOnlyList<string> editable = reason is not null ? []
            : state.Category?.Value == "GeneralSubmission" ? PackageMetadataEdit.Fields : PackageMetadataEdit.ImportedFields;
        var metadata = creation?.MetaData;
        var originalSource = creation is null ? null : new Uri(creation.AbsoluteUri);
        var original = creation is null ? null : new PackageOriginalResponse(
            new(metadata?.Title, metadata?.Type, metadata?.Source, metadata?.RefId),
            initialSeverity?.Severity, initialSeverity is not null,
            PackageSourceReference.FileNameForResponse(creation.FileName, originalSource),
            PackageSourceReference.ForResponse(originalSource), creation.UTC.ToUniversalTime());

        var modified = revision is null ? null : PackageMetadataEdit.Fields.Where(field =>
            field == PackageMetadataEdit.Severity ? state.Severity != original!.Severity
                : !string.Equals(PackageMetadataEdit.Value(state.MetaData, field), PackageMetadataEdit.Value(metadata, field), StringComparison.Ordinal)).ToArray();
        return new PackageEditContextResponse(revision, editable, reason, original, modified);
    }

    private static PackageEditConflictException UnavailableOriginal() =>
        new("originalUnavailable", "The retained stream cannot establish the original Package.");

    private static string Revision(string packageId, long version, Guid headId) {
        var identity = FormattableString.Invariant($"package-edit-v1\n{version}\n{headId:N}\n{packageId}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}

internal sealed class PackageEditValidationException(string message) : Exception(message) { }

internal sealed class PackageEditConflictException(string reason, string message) : Exception(message)
{
    internal string Reason { get; } = reason;
}
