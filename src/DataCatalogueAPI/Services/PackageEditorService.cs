using System.Security.Cryptography;
using System.Text;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalague.Api.Services;

/// <summary>Reads and conditionally edits catalogue fields on one authoritative Package stream.</summary>
public sealed class PackageEditorService(InMemoryEventStore store, StreamNameMap streams)
{
    internal sealed record Snapshot(PackageState State, PackageEditContextResponse Context);
    private sealed record EditSnapshot(
        Snapshot View, int Version, Guid HeadId, PackageCreated? Creation, SeverityUpdated? InitialSeverity);

    internal Snapshot? Read(string id, CancellationToken token, int contractVersion = 1) {
        ValidateVersion(contractVersion);
        return this.ReadSnapshot(id, streams.GetStreamName(new PackageId(id)), contractVersion, token)?.View;
    }

    internal Snapshot? Edit(string id, PackageEditRequest request, string actor, CancellationToken token) {
        ValidateVersion(request.ContractVersion);
        if (request.HasDescriptions && (request.ContractVersion != 2 || request.Descriptions is null)) {
            throw new PackageEditValidationException("Supply a descriptions array only with contractVersion=2.");
        }
        try {
            PackageDescriptionEdit.Validate(request.Descriptions, token);
        }
        catch (InvalidDataException exception) {
            throw new PackageEditValidationException(exception.Message);
        }

        var stream = streams.GetStreamName(new PackageId(id));
        var snapshot = this.ReadSnapshot(id, stream, request.ContractVersion, token);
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
        PackageDescription[]? descriptionChange = null;
        if (request.Descriptions is { } descriptions) {
            if (context.DescriptionEdit?.ReadOnlyReason is { } descriptionReason) {
                throw new PackageEditValidationException($"Descriptions are read-only for this Package ({descriptionReason}).");
            }
            PackageDescription[] desired;
            try {
                desired = PackageDescriptionEdit.Resolve(descriptions, state.Descriptions, snapshot.Creation?.Descriptions);
            }
            catch (InvalidDataException exception) {
                throw new PackageEditValidationException(exception.Message);
            }
            if (PackageDescriptionEdit.Inspect(desired, token) != PackageDescriptionEdit.SnapshotStatus.Valid) {
                throw new PackageEditValidationException("The resulting description snapshot must fit in 8192 JSON bytes.");
            }
            if (!PackageDescriptionEdit.Same(state.Descriptions, desired, token)) { descriptionChange = desired; }
        }

        token.ThrowIfCancellationRequested();
        // A no-op is linearized at the same stream read used for the revision check.
        if (changed.Count == 0 && severityChange is null && descriptionChange is null) { return snapshot.View; }

        var operation = Guid.NewGuid();
        var utc = DateTimeOffset.UtcNow;
        var events = new List<NewStreamEvent>(3);
        if (changed.Count > 0) {
            events.Add(new NewStreamEvent(Guid.NewGuid(), new MetadataUpdated(changed, utc, actor, operation), new()));
        }
        if (severityChange is { } newSeverity) {
            events.Add(new NewStreamEvent(Guid.NewGuid(), new SeverityUpdated(newSeverity, utc, actor) { EditOperationId = operation }, new()));
        }

        if (descriptionChange is not null) {
            events.Add(new NewStreamEvent(Guid.NewGuid(), new DescriptionsUpdated(descriptionChange, utc, actor, operation), new()));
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
        var modified = CompareMetadata(state, snapshot.Creation!.MetaData, snapshot.InitialSeverity!.Severity);
        // Eligibility and original evidence cannot change in this batch. Reuse the
        // earlier comparison for unchanged descriptions, including large legacy lists.
        var descriptionsModified = descriptionChange is null
            ? context.ModifiedFields!.Contains(PackageDescriptionEdit.Field)
            : !PackageDescriptionEdit.Same(state.Descriptions, snapshot.Creation.Descriptions, CancellationToken.None);
        if (descriptionsModified) { modified = [.. modified, PackageDescriptionEdit.Field]; }
        return new Snapshot(state, context with { EditRevision = revision, ModifiedFields = modified });
    }

    private EditSnapshot? ReadSnapshot(string id, StreamName stream, int contractVersion, CancellationToken token) {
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
                    or GeometryReplaced or DetailedGeometryAdded or DescriptionsUpdated)) {
                complete = false;
            }
            if (item.Payload is { } payload) { state = state.When(payload); }
        }
        if (state.Id?.Value != id) { throw UnavailableOriginal(); }

        var head = events[^1];
        var version = checked((int)(ulong)head.Revision);
        var revision = complete ? Revision(id, version, head.Id) : null;
        return new EditSnapshot(new Snapshot(state, BuildContext(state, creation, initialSeverity, revision, contractVersion, token)),
            version, head.Id, creation, initialSeverity);
    }

    private static PackageEditContextResponse BuildContext(
        PackageState state, PackageCreated? creation, SeverityUpdated? initialSeverity, string? revision,
        int contractVersion, CancellationToken token) {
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

        var modified = revision is null ? null : CompareMetadata(state, metadata, initialSeverity!.Severity);
        var context = new PackageEditContextResponse(revision, editable, reason, original, modified);
        if (contractVersion == 1) { return context; }

        var generalSubmission = state.Category?.Value == "GeneralSubmission";
        var descriptionReason = reason;
        if (!generalSubmission) {
            return context with { ContractVersion = 2, DescriptionEdit = new(descriptionReason ?? "importedCategory") };
        }

        var originalEntries = creation?.Descriptions;
        var currentStatus = PackageDescriptionEdit.Inspect(state.Descriptions, token);
        var originalStatus = PackageDescriptionEdit.Inspect(originalEntries, token);
        var comparable = currentStatus != PackageDescriptionEdit.SnapshotStatus.Malformed &&
            originalStatus != PackageDescriptionEdit.SnapshotStatus.Malformed;
        descriptionReason ??= !comparable ? "descriptionDataUnavailable"
            : currentStatus == PackageDescriptionEdit.SnapshotStatus.OverLimit ||
              originalStatus == PackageDescriptionEdit.SnapshotStatus.OverLimit ? "descriptionLimitExceeded" : null;

        if (comparable && original is not null) {
            original = original with { DescriptionSnapshot = new(originalEntries?.ToArray()) };
            if (modified is not null && !PackageDescriptionEdit.Same(state.Descriptions, originalEntries, token)) {
                modified = [.. modified, PackageDescriptionEdit.Field];
            }
        }
        return context with {
            ContractVersion = 2,
            ComparisonScope = comparable ? "metadataSeverityAndDescriptions" : context.ComparisonScope,
            DescriptionEdit = new(descriptionReason),
            EditableFields = descriptionReason is null ? [.. editable, PackageDescriptionEdit.Field] : editable,
            Original = original,
            ModifiedFields = modified,
        };
    }

    private static string[] CompareMetadata(PackageState state, PackageMetaData? original, ulong severity) =>
        PackageMetadataEdit.Fields.Where(field => field == PackageMetadataEdit.Severity
            ? state.Severity != severity
            : !string.Equals(PackageMetadataEdit.Value(state.MetaData, field), PackageMetadataEdit.Value(original, field), StringComparison.Ordinal))
            .ToArray();

    private static void ValidateVersion(int contractVersion) {
        if (contractVersion is not (1 or 2)) {
            throw new PackageEditValidationException("Supply contractVersion once as 1 or 2.");
        }
    }

    private static PackageEditConflictException UnavailableOriginal() =>
        new("originalUnavailable", "The retained stream cannot establish the original Package.");

    internal static string Revision(string packageId, long version, Guid headId) {
        var identity = FormattableString.Invariant($"package-edit-v1\n{version}\n{headId:N}\n{packageId}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}

internal sealed class PackageEditValidationException(string message) : Exception(message) { }

internal sealed class PackageEditConflictException(string reason, string message) : Exception(message)
{
    internal string Reason { get; } = reason;
}
