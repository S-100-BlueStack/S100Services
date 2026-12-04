using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Commands;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using DataCatalague.Api.Services.Commands;
using Eventuous;
using Microsoft.Extensions.Logging.Abstractions;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageEditorTests
{
    private const string Actor = @"PROD\B123456";
    private const string Id = "package";
    private static readonly StreamNameMap Streams = new();
    private static StreamName Stream(string id = Id) => Streams.GetStreamName(new PackageId(id));
    private static readonly DateTimeOffset Created = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0UL)]
    [InlineData(9007199254740993UL)]
    [InlineData(ulong.MaxValue)]
    public async Task Original_survives_combined_edit_revert_and_no_op(ulong initial) {
        var store = new InMemoryEventStore();
        await Create(store, severity: initial);
        var editor = new PackageEditorService(store, Streams);
        var original = editor.Read(Id, default)!;
        Assert.Equal(initial, original.Context.Original!.Severity);
        Assert.True(original.Context.Original.SeverityAvailable);
        Assert.Empty(original.Context.ModifiedFields!);
        Assert.Null(original.Context.Original.MetaData.RefId);
        Assert.Equal("/sources/input.zip", original.Context.Original.AbsoluteUri);
        var newSeverity = initial == 0 ? ulong.MaxValue : 0;
        var edited = editor.Edit(Id, new PackageEditRequest {
            ExpectedRevision = original.Context.EditRevision!,
            MetaData = new() { Title = " A\u030Arhus ", RefId = "Køl-001", Source = null },
            Severity = newSeverity,
        }, Actor, default)!;
        Assert.Equal(" A\u030Arhus ", edited.State.MetaData!.Title);
        Assert.Equal(newSeverity, edited.State.Severity);
        Assert.Equal(original.Context.Original, edited.Context.Original);
        Assert.Equal(new[] { "metaData.title", "metaData.source", "metaData.refId", "severity" }, edited.Context.ModifiedFields);
        Assert.Equal(original.State.MetaData!.ShortId, edited.State.MetaData.ShortId);
        Assert.Equal(original.State.MetaData.CreatedUTC, edited.State.MetaData.CreatedUTC);
        Assert.Equal(original.State.GeometryRef, edited.State.GeometryRef);
        AssertDetailedGeometryEqual(original.State.DetailedGeometry, edited.State.DetailedGeometry);
        Assert.Equal(original.State.Descriptions, edited.State.Descriptions);
        Assert.Equal(original.State.Charts, edited.State.Charts);
        Assert.Equal(original.State.DisplayScale, edited.State.DisplayScale);
        Assert.Equal(original.State.AbsoluteUri, edited.State.AbsoluteUri);
        Assert.Equal(original.State.FileName, edited.State.FileName);
        Assert.Equal(edited.Context.EditRevision, editor.Read(Id, default)!.Context.EditRevision);

        var operation = store.ReadPackageStream(Stream(), default)!;
        var metadata = Assert.IsType<MetadataUpdated>(operation[^2].Payload);
        var severity = Assert.IsType<SeverityUpdated>(operation[^1].Payload);
        Assert.Equal(metadata.EditOperationId, severity.EditOperationId);
        Assert.Equal(Actor, metadata.Actor);
        Assert.Equal(metadata.Actor, severity.Actor);
        Assert.Equal(metadata.UTC, severity.UTC);
        Assert.NotEqual(operation[^2].Id, metadata.EditOperationId);
        Assert.NotEqual(operation[^1].Id, metadata.EditOperationId);
        Assert.Throws<PackageEditConflictException>(() => editor.Edit(Id,
            new PackageEditRequest { ExpectedRevision = original.Context.EditRevision!, Severity = newSeverity }, Actor, default));

        var reverted = editor.Edit(Id, new PackageEditRequest {
            ExpectedRevision = edited.Context.EditRevision!,
            MetaData = new() { Title = original.State.MetaData.Title, Source = "Kilde", RefId = null },
            Severity = initial,
        }, Actor, default)!;
        Assert.Empty(reverted.Context.ModifiedFields!);
        var noOp = editor.Edit(Id, new PackageEditRequest {
            ExpectedRevision = reverted.Context.EditRevision!, MetaData = new() { RefId = null }, Severity = initial,
        }, Actor, default)!;
        Assert.Equal(reverted.Context.EditRevision, noOp.Context.EditRevision);
        Assert.Equal(reverted.State.LastUpdatedUtc, noOp.State.LastUpdatedUtc);
        Assert.Equal(operation.Count + 2, store.ReadPackageStream(Stream(), default)!.Count);

        var history = await History(store).GetAsync(Id, null, 100, default);
        Assert.Equal(2, history!.Items.Count(entry => entry.EventType == "metadataUpdated"));
        Assert.Equal(3, history.Items.Count(entry => entry.EventType == "severityUpdated"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task First_metadata_edit_preserves_creation_identity_and_timestamp(bool hasMetadata) {
        var store = new InMemoryEventStore();
        var originalMetadata = hasMetadata
            ? new PackageMetaData("GS-001-26", null, null, null, null, Created.AddDays(-1))
            : null;
        await store.AppendEvents(Stream(), ExpectedStreamVersion.NoStream, [
            Event(Creation() with { MetaData = originalMetadata }),
            Event(new SeverityUpdated(7, Created)),
        ], default);

        var editor = new PackageEditorService(store, Streams);
        var before = editor.Read(Id, default)!;
        Assert.Equal(originalMetadata, before.State.MetaData);

        var result = editor.Edit(Id, Title(before, "New title"), Actor, default)!;
        var current = editor.Read(Id, default)!;
        Assert.Equal(result.State.MetaData, current.State.MetaData);
        var metadata = Assert.IsType<PackageMetaData>(current.State.MetaData);
        Assert.Equal(originalMetadata?.ShortId, metadata.ShortId);
        Assert.Equal(originalMetadata?.CreatedUTC, metadata.CreatedUTC);
        Assert.Equal("New title", metadata.Title);
        Assert.Equal(before.Context.Original, current.Context.Original);
        Assert.Null(current.Context.Original!.MetaData.Title);
        Assert.Equal(Created, current.Context.Original.CreatedAtUtc);
        Assert.Equal(new[] { "metaData.title" }, current.Context.ModifiedFields);
    }

    [Theory]
    [InlineData("NoticeToMariners")]
    [InlineData("MarineAggregateExtraction")]
    [InlineData("WorkZone")]
    [InlineData("ENC")]
    [InlineData("Landdata")]
    [InlineData("CoastAndRock")]
    public async Task Imported_categories_allow_local_label_and_severity_only(string category) {
        var store = new InMemoryEventStore();
        await Create(store, category: category);
        var editor = new PackageEditorService(store, Streams);
        var before = editor.Read(Id, default)!;
        Assert.Equal(new[] { "metaData.title", "severity" }, before.Context.EditableFields);
        foreach (var forbidden in new PackageEditMetadataRequest[] {
            new() { Title = null }, new() { Type = "x" }, new() { Source = "Kilde" }, new() { RefId = null },
        }) {
            Assert.Throws<PackageEditValidationException>(() => editor.Edit(Id,
                new PackageEditRequest { ExpectedRevision = before.Context.EditRevision!, MetaData = forbidden, Severity = 1 }, Actor, default));
        }
        Assert.Equal(3, store.ReadPackageStream(Stream(), default)!.Count);
        var label = editor.Edit(Id, Title(before, "Local label"), Actor, default)!;
        Assert.Equal(before.State.Severity, label.State.Severity);
        Assert.Equal(new[] { "metaData.title" }, label.Context.ModifiedFields);
        var severity = editor.Edit(Id, new PackageEditRequest { ExpectedRevision = label.Context.EditRevision!, Severity = 0 }, Actor, default)!;
        Assert.Equal("Local label", severity.State.MetaData!.Title);
        Assert.Equal(before.State.MetaData!.Source, severity.State.MetaData.Source);
        Assert.Equal(before.State.MetaData.Type, severity.State.MetaData.Type);
        Assert.Equal(before.State.MetaData.RefId, severity.State.MetaData.RefId);
    }

    [Fact]
    public async Task Original_is_available_after_atomic_creation_with_an_automatic_binding() {
        var store = new InMemoryEventStore();
        var binding = new Binding();
        await binding.Create("package::enc", Id, "enc", Actor);
        var package = new Package();
        var creation = Creation();
        await package.CreatePackage(Id, creation.Category, creation.FileName, creation.AbsoluteUri,
            creation.GeometryRef, ulong.MaxValue, creation.MetaData, creation.DisplayScale);
        await store.AppendEvents([
            new NewStreamAppend(Streams.GetStreamName(new BindingId("package::enc")), ExpectedStreamVersion.NoStream, binding.Changes.Select(Event).ToArray()),
            new NewStreamAppend(Stream(), ExpectedStreamVersion.NoStream, package.Changes.Select(Event).ToArray()),
        ], default);

        var editor = new PackageEditorService(store, Streams);
        var current = editor.Read(Id, default)!;
        Assert.Equal(ulong.MaxValue, current.Context.Original!.Severity);
        Assert.Empty(current.Context.ModifiedFields!);
        var after = editor.Edit(Id, Title(current, "Current label"), Actor, default)!;
        Assert.Equal(creation.MetaData!.Title, after.Context.Original!.MetaData.Title);
        var history = (await History(store).GetAsync(Id, null, 100, default))!;
        Assert.Contains(history.Items, item => item.EventType == "pipelineAssigned" && item.PipelineId == "enc");
    }

    [Fact]
    public async Task Separate_revision_one_severity_is_not_creation_evidence() {
        var store = new InMemoryEventStore();
        await store.AppendEvents(Stream(), ExpectedStreamVersion.NoStream, [Event(Creation())], default);
        await store.AppendEvents(Stream(), new ExpectedStreamVersion(0), [Event(new SeverityUpdated(42, Created))], default);
        var editor = new PackageEditorService(store, Streams);
        var read = editor.Read(Id, default)!;
        Assert.Equal(42UL, read.State.Severity);
        Assert.Equal("Original Ærø", read.Context.Original!.MetaData.Title);
        Assert.False(read.Context.Original.SeverityAvailable);
        Assert.Null(read.Context.Original.Severity);
        Assert.Null(read.Context.ModifiedFields);
        Assert.Null(read.Context.EditRevision);
        Assert.Empty(read.Context.EditableFields);
        var rejected = Assert.Throws<PackageEditConflictException>(() => editor.Edit(Id,
            new PackageEditRequest { ExpectedRevision = new string('A', 64), Severity = 9 }, Actor, default));
        Assert.Equal("originalUnavailable", rejected.Reason);
        Assert.Equal(2, store.ReadPackageStream(Stream(), default)!.Count);
        var newest = (await History(store).GetAsync(Id, null, 1, default))!.Items.Single();
        Assert.Null(newest.Actor);
        var change = Assert.Single(newest.Changes!);
        Assert.False(change.PreviousValueAvailable);
        Assert.Null(change.Before);
        Assert.Equal("42", change.After);
    }

    [Fact]
    public async Task Prior_values_use_revision_order_before_tied_timestamp_cursor_paging() {
        var store = new InMemoryEventStore();
        var operation = Guid.NewGuid();
        await store.AppendEvents(Stream(), ExpectedStreamVersion.NoStream,
            [Event(Creation()), Event(new SeverityUpdated(ulong.MaxValue, Created))], default);
        await store.AppendEvents(Stream(), new ExpectedStreamVersion(1), [
            Event(new MetadataUpdated(new Dictionary<string, string?> { ["metaData.refId"] = "Æ-001" }, Created, Actor, operation)),
            Event(new SeverityUpdated(9007199254740993UL, Created, Actor) { EditOperationId = operation }),
        ], default);
        await store.AppendEvents(Stream(), new ExpectedStreamVersion(3), [
            Event(new MetadataUpdated(new Dictionary<string, string?> { ["metaData.refId"] = null }, Created, Actor, Guid.NewGuid())),
            Event(new SeverityUpdated(0, Created)),
        ], default);
        var binding = new BindingCommandService(store);
        (await binding.Handle(new DispatcherCommands.Bind("package::enc", Id, "enc"), default)).ThrowIfError();
        (await binding.Handle(new DispatcherCommands.Unbind("package::enc"), default)).ThrowIfError();

        var service = History(store);
        var entries = new List<PackageHistoryEventResponse>();
        Guid? before = null;
        do {
            var page = (await service.GetAsync(Id, before, 1, default))!;
            entries.Add(Assert.Single(page.Items));
            before = page.NextBefore;
        } while (before.HasValue);
        Assert.Equal(8, entries.Count);
        Assert.Contains(entries, e => e.EventType == "pipelineUnassigned");
        Assert.Contains(entries, e => e.EventType == "packageCreated");
        var changes = entries.Where(e => e.Changes is not null).ToArray();
        Assert.Equal(new[] {
            new PackageHistoryFieldChangeResponse("severity", true, "9007199254740993", "0"),
            new PackageHistoryFieldChangeResponse("metaData.refId", true, "Æ-001", null),
            new PackageHistoryFieldChangeResponse("severity", true, "18446744073709551615", "9007199254740993"),
            new PackageHistoryFieldChangeResponse("metaData.refId", true, null, "Æ-001"),
        }, changes.Select(e => Assert.Single(e.Changes!)));
        Assert.Null(changes[0].Actor);
        Assert.Equal(operation, changes[2].EditOperationId);
        Assert.Equal(operation, changes[3].EditOperationId);
        Assert.Equal(Actor, service.FindEvent(Id, changes[3].Id, default)!.Actor);
        Assert.Null(Assert.Single(entries, e => e.EventType == "severityUpdated" && e.Severity == "18446744073709551615").Changes);
    }

    [Fact]
    public async Task Recreated_stream_and_intervening_changes_reject_entire_append() {
        var store = new InMemoryEventStore();
        await Create(store);
        var editor = new PackageEditorService(store, Streams);
        var original = editor.Read(Id, default)!;
        var head = store.ReadPackageStream(Stream(), default)![^1];
        await store.DeleteStream(Stream(), new ExpectedStreamVersion(2), default);
        await Create(store);
        await Create(store, id: "other");
        Assert.Throws<PackageEditConflictException>(() => editor.Edit("other", Title(original, "Cross Package"), Actor, default));
        Assert.Throws<PackageEditConflictException>(() => editor.Edit(Id, Title(original, "Old stream"), Actor, default));
        var pendingEdit = new[] {
            Event(new MetadataUpdated(new Dictionary<string, string?> { ["metaData.title"] = "Uncommitted" }, Created, Actor, Guid.NewGuid())),
            Event(new SeverityUpdated(0, Created, Actor)),
        };
        Assert.Throws<WrongVersion>(() => store.AppendPackageEdit(Stream(), new ExpectedStreamVersion(2), head.Id, pendingEdit, default));

        var commands = new PackageCommandService(store);
        var intervening = new object[] {
            new PackagesCommands.UpdateSeverity(Id, 19, Actor),
            new PackagesCommands.ReplaceGeometry(Id, "new-aoi", new("p", null, null), Actor: Actor),
            new PackagesCommands.ChangeDiscarded(Id, Guid.NewGuid(), true, "reason", Actor),
            new PackagesCommands.ChangeDiscarded(Id, Guid.NewGuid(), false, null, Actor),
        };
        foreach (var command in intervening) {
            var snapshot = editor.Read(Id, default)!;
            var stream = store.ReadPackageStream(Stream(), default)!;
            switch (command) {
                case PackagesCommands.UpdateSeverity severity: (await commands.Handle(severity, default)).ThrowIfError(); break;
                case PackagesCommands.ReplaceGeometry geometry: (await commands.Handle(geometry, default)).ThrowIfError(); break;
                case PackagesCommands.ChangeDiscarded decision: (await commands.Handle(decision, default)).ThrowIfError(); break;
            }
            Assert.Throws<WrongVersion>(() => store.AppendPackageEdit(Stream(), new ExpectedStreamVersion(stream.Count - 1), stream[^1].Id, pendingEdit, default));
            var conflict = Assert.Throws<PackageEditConflictException>(() => editor.Edit(Id, Title(snapshot, "Stale"), Actor, default));
            if (command is PackagesCommands.ChangeDiscarded { Discarded: true }) {
                Assert.Equal("discarded", conflict.Reason);
                Assert.Empty(editor.Read(Id, default)!.Context.EditableFields);
            }
            else {
                Assert.Equal("staleRevision", conflict.Reason);
            }
            Assert.Equal(stream.Count + 1, store.ReadPackageStream(Stream(), default)!.Count);
        }
        Assert.Null(editor.Read(Id, default)!.Context.ReadOnlyReason);
        Assert.Equal("new-aoi", editor.Read(Id, default)!.State.GeometryRef);
        Assert.Equal("Original Ærø", editor.Read(Id, default)!.State.MetaData!.Title);
    }

    [Fact]
    public async Task Protected_fields_remain_comparable_and_oversized_legacy_values_survive_untouched() {
        var store = new InMemoryEventStore();
        var legacyTitle = new string('x', 600);
        var original = Creation();
        await store.AppendEvents(Stream(), ExpectedStreamVersion.NoStream, [
            Event(original with { Category = "WorkZone", MetaData = original.MetaData! with { Title = legacyTitle } }),
            Event(new SeverityUpdated(7, Created)),
        ], default);
        var historical = new MetadataUpdated(new Dictionary<string, string?> { ["metaData.refId"] = "CASE-002" }, Created, Actor, Guid.NewGuid());
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var replay = JsonSerializer.Deserialize<MetadataUpdated>(JsonSerializer.Serialize(historical, options), options)!;
        await store.AppendEvents(Stream(), new ExpectedStreamVersion(1), [Event(replay)], default);
        var editor = new PackageEditorService(store, Streams);
        var before = editor.Read(Id, default)!;
        Assert.Equal(new[] { "metaData.refId" }, before.Context.ModifiedFields);
        Assert.DoesNotContain("metaData.refId", before.Context.EditableFields);
        var after = editor.Edit(Id,
            new PackageEditRequest { ExpectedRevision = before.Context.EditRevision!, Severity = 0 }, Actor, default)!;
        Assert.Equal(legacyTitle, after.State.MetaData!.Title);
        Assert.Equal(legacyTitle, after.Context.Original!.MetaData.Title);
        Assert.Null(after.Context.Original.MetaData.RefId);
        Assert.Equal("CASE-002", after.State.MetaData.RefId);
    }

    [Fact]
    public async Task Cancellation_before_commit_leaves_state_and_history_unchanged() {
        var store = new InMemoryEventStore();
        await Create(store);
        var editor = new PackageEditorService(store, Streams);
        var before = editor.Read(Id, default)!;
        var head = store.ReadPackageStream(Stream(), default)![^1];
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => editor.Edit(Id, Title(before, "Cancelled"), Actor, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => store.AppendPackageEdit(Stream(), new ExpectedStreamVersion(2), head.Id,
            [Event(new SeverityUpdated(0, Created, Actor))], cancellation.Token));
        Assert.Equal(before.Context.EditRevision, editor.Read(Id, default)!.Context.EditRevision);
        Assert.Equal(3, store.ReadPackageStream(Stream(), default)!.Count);
    }

    [Theory]
    [InlineData("https://editor:credential@example.org/folder/source.zip?token=private#fragment", "source.zip", "source.zip")]
    [InlineData("https://editor:credential@example.org?token=private", "", "")]
    [InlineData("file:///C:/incoming/source%20file.zip#fragment", "source%20file.zip", "source%20file.zip")]
    [InlineData("ftp://example.org/folder/source.zip?token=private#fragment", "source.zip", "source.zip")]
    [InlineData("urn:example:manual", "example:manual", "urn:example:manual")]
    [InlineData("database://b538a105-cb34-490c-9d2b-3603f1a7837b", "b538a105-cb34-490c-9d2b-3603f1a7837b", "b538a105-cb34-490c-9d2b-3603f1a7837b")]
    public void Reference_filenames_use_the_uri_path_or_bare_database_host(
        string reference, string expectedDerivedFileName, string expectedLegacyFileName) {
        var uri = new Uri(reference);
        Assert.Equal(expectedDerivedFileName, PackageSourceReference.GetReferenceFileName(uri));
        Assert.Equal(expectedDerivedFileName, PackageSourceReference.FileNameForResponse(expectedDerivedFileName, uri));
        Assert.Equal(expectedLegacyFileName, PackageSourceReference.FileNameForResponse(Path.GetFileName(reference), uri));
        Assert.DoesNotContain("token=private", PackageSourceReference.ForResponse(uri)!);
    }

    private static void AssertDetailedGeometryEqual(DetailedGeometry? expected, DetailedGeometry? actual) {
        if (expected is null) {
            Assert.Null(actual);
            return;
        }

        var details = Assert.IsType<DetailedGeometry>(actual);
        Assert.Equal(expected.PointRef, details.PointRef);
        Assert.Equal(expected.CurveRef, details.CurveRef);
        Assert.Equal(expected.SurfaceRef, details.SurfaceRef);
        Assert.Equal<string>(expected.PointRefs, details.PointRefs);
    }

    private static PackageEditRequest Title(PackageEditorService.Snapshot snapshot, string title) =>
        new() { ExpectedRevision = snapshot.Context.EditRevision!, MetaData = new() { Title = title } };

    private static async Task Create(InMemoryEventStore store, string id = Id, string category = "GeneralSubmission", ulong severity = 7) {
        var created = Creation() with { PackageId = id, Category = category };
        (await new PackageCommandService(store).Handle(new PackagesCommands.CreatePackage(
            id, category, created.FileName, created.AbsoluteUri, created.GeometryRef, severity, created.MetaData,
            created.DisplayScale, new("point", "curve", "surface") { PointRefs = ["point", "point-2"] },
            created.Descriptions, created.Charts, Actor), default)).ThrowIfError();
    }

    private static PackageCreated Creation() => new(Id, "GeneralSubmission", "input.zip", "https://example.org/sources/input.zip?private=x",
        "original-aoi", new("GS-001-26", "Original type", "Original Ærø", "Kilde", null, CreatedUTC: null),
        new(4000, 9999), Created, [new("da", "<p>Oprindelig</p>")], [new("001", 7)], Actor);

    private static NewStreamEvent Event(object payload) => new(Guid.NewGuid(), payload, new());
    private static PackageHistoryService History(InMemoryEventStore store) =>
        new(store, Streams, new InMemoryPipelineRepository(NullLogger<InMemoryPipelineRepository>.Instance));
}
