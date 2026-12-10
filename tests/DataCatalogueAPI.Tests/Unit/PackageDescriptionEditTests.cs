using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using DataCatalague.Api.Services;
using Eventuous;
using Microsoft.Extensions.Logging.Abstractions;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageDescriptionEditTests
{
    private const string Id = "package";
    private const string Actor = @"PROD\B123456";
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly StreamNameMap Streams = new();
    private static StreamName Stream => Streams.GetStreamName(new PackageId(Id));
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Edit_reorders_preserves_replaces_and_restores_exact_original_values() {
        const string html = " <b data-value=\"X\">&lt; Æ</b>\r\n\t<script>legacy</script> ";
        PackageDescription[] original = [new(null, html), new("", "<i>second</i>"), new(null, html)];
        var store = await Seed(original);
        var editor = new PackageEditorService(store, Streams);
        var initial = editor.Read(Id, default, 2)!;
        Assert.Equal("metadataSeverityAndDescriptions", initial.Context.ComparisonScope);
        Assert.Equal("descriptions", initial.Context.EditableFields[^1]);
        Assert.Empty(initial.Context.ModifiedFields!);
        Assert.Equal(original, initial.Context.Original!.DescriptionSnapshot!.Entries);
        initial.State.Descriptions![0] = new("bad", "mutation");
        Assert.Equal(original, editor.Read(Id, default, 2)!.State.Descriptions);

        var edited = editor.Edit(Id, new PackageEditRequest {
            ContractVersion = 2,
            ExpectedRevision = initial.Context.EditRevision!,
            MetaData = new() { Title = "Updated" },
            Severity = ulong.MaxValue - 1,
            Descriptions = [
                Current(2),
                new() { CurrentIndex = Index(0), Language = "en" },
                new() { Language = null, Text = " <b>&lt;&\"'😀e\u0301\r\n\t> " },
                Current(1),
            ],
        }, Actor, default)!;
        Assert.Equal(new PackageDescription[] {
            original[2], new("en", html), new(null, " &lt;b&gt;&amp;lt;&amp;\"'😀e\u0301\r\n\t&gt; "), original[1],
        }, edited.State.Descriptions);
        Assert.Equal(new[] { "metaData.title", "severity", "descriptions" }, edited.Context.ModifiedFields);
        Assert.Equal(initial.State.GeometryRef, edited.State.GeometryRef);
        Assert.Equal(initial.State.AbsoluteUri, edited.State.AbsoluteUri);
        Assert.Equal(initial.State.DisplayScale, edited.State.DisplayScale);
        Assert.Equal(initial.State.Charts, edited.State.Charts);
        Assert.Equal(initial.State.MetaData!.ShortId, edited.State.MetaData!.ShortId);
        Assert.Equal(original, edited.Context.Original!.DescriptionSnapshot!.Entries);

        var events = store.ReadPackageStream(Stream, default)!;
        var metadata = Assert.IsType<MetadataUpdated>(events[2].Payload);
        var severity = Assert.IsType<SeverityUpdated>(events[3].Payload);
        var description = Assert.IsType<DescriptionsUpdated>(events[4].Payload);
        Assert.Equal(metadata.EditOperationId, severity.EditOperationId);
        Assert.Equal(metadata.EditOperationId, description.EditOperationId);
        Assert.Equal(metadata.UTC, description.UTC);
        Assert.Equal(severity.UTC, description.UTC);
        Assert.Equal(Actor, description.Actor);
        Assert.Equal(description.UTC, edited.State.LastUpdatedUtc);
        Assert.Equal(5, events.Select(item => item.Id).Distinct().Count());
        edited.State.Descriptions![0] = new("bad", "mutation");
        Assert.Equal(original[2], description.Descriptions![0]);

        var history = History(store);
        var first = (await history.GetAsync(Id, null, 1, default, 2))!;
        var item = Assert.Single(first.Items);
        Assert.Equal(events[4].Id, item.Id);
        Assert.Equal(item.Id, first.NextBefore);
        Assert.Null(item.Changes);
        Assert.True(item.DescriptionChange!.PreviousValueAvailable);
        Assert.Equal(original, item.DescriptionChange.Before);
        Assert.Equal(description.Descriptions, item.DescriptionChange.After);
        Assert.Equal(Actor, history.FindEvent(Id, item.Id, default)!.Actor);
        Assert.Null(history.FindEvent("other", item.Id, default));
        var second = (await history.GetAsync(Id, first.NextBefore, 1, default, 2))!;
        Assert.Equal(severity.EditOperationId, Assert.Single(second.Items).EditOperationId);

        var legacy = editor.Read(Id, default)!;
        Assert.Equal("metadataAndSeverity", legacy.Context.ComparisonScope);
        Assert.Null(legacy.Context.Original!.DescriptionSnapshot);
        var legacyEdit = editor.Edit(Id, new() {
            ExpectedRevision = legacy.Context.EditRevision!, MetaData = new() { Title = "Legacy edit" },
        }, Actor, default)!;
        Assert.Equal(description.Descriptions, legacyEdit.State.Descriptions);

        var restored = editor.Edit(Id, Edit(legacyEdit, Original(0), Original(1), Original(2)), Actor, default)!;
        Assert.Equal(original, restored.State.Descriptions);
        Assert.Equal(new[] { "metaData.title", "severity" }, restored.Context.ModifiedFields);
        await Assert.ThrowsAsync<PackageHistoryUpgradeException>(() => history.GetAsync(Id, first.NextBefore, 1, default));
        Assert.Equal(original, Assert.IsType<PackageCreated>(events[0].Payload).Descriptions);
    }

    [Fact]
    public async Task Null_empty_and_encoded_equal_are_no_ops_with_exact_history_and_stale_indices_conflict() {
        var store = await Seed(null);
        var editor = new PackageEditorService(store, Streams);
        var initial = editor.Read(Id, default, 2)!;
        Assert.Null(initial.Context.Original!.DescriptionSnapshot!.Entries);
        Assert.Same(initial.State.Descriptions, editor.Edit(Id, Edit(initial), Actor, default)!.State.Descriptions);
        Assert.Equal(2, store.ReadPackageStream(Stream, default)!.Count);

        var added = editor.Edit(Id, Edit(initial, new PackageDescriptionEditEntryRequest {
            Language = null,
            Text = "A&B",
        }), Actor, default)!;

        var same = editor.Edit(Id, Edit(added, new PackageDescriptionEditEntryRequest {
            CurrentIndex = Index(0),
            Text = "A&B",
        }), Actor, default)!;
        Assert.Equal(added.Context.EditRevision, same.Context.EditRevision);
        Assert.Equal(added.State.LastUpdatedUtc, same.State.LastUpdatedUtc);
        var stale = Assert.Throws<PackageEditConflictException>(() => editor.Edit(Id, Edit(initial, Current(999)), Actor, default));
        Assert.Equal("staleRevision", stale.Reason);
        Assert.Throws<PackageEditValidationException>(() => editor.Edit(Id, Edit(same, Current(999)), Actor, default));
        var cleared = editor.Edit(Id, Edit(added), Actor, default)!;
        Assert.Empty(cleared.State.Descriptions!);
        Assert.Empty(cleared.Context.ModifiedFields!);
        var history = (await History(store).GetAsync(Id, null, 100, default, 2))!;
        var changes = history.Items.Where(item => item.DescriptionChange is not null).Select(item => item.DescriptionChange!).ToArray();
        Assert.Equal(2, changes.Length);
        Assert.Empty(changes[0].After);
        Assert.Equal("A&amp;B", Assert.Single(changes[0].Before!).Description);
        Assert.True(changes[1].PreviousValueAvailable);
        Assert.Null(changes[1].Before);
    }

    [Theory]
    [InlineData("NoticeToMariners")]
    [InlineData("MarineAggregateExtraction")]
    [InlineData("WorkZone")]
    [InlineData("ENC")]
    [InlineData("Landdata")]
    [InlineData("CoastAndRock")]
    public async Task Imported_categories_reject_a_description_list_without_committing_other_changes(string category) {
        var store = await Seed([new("en", "<b>source</b>")], category);
        var editor = new PackageEditorService(store, Streams);
        var initial = editor.Read(Id, default, 2)!;
        Assert.Equal(new[] { "metaData.title", "severity" }, initial.Context.EditableFields);
        Assert.Equal("importedCategory", initial.Context.DescriptionEdit!.ReadOnlyReason);
        Assert.Equal("metadataAndSeverity", initial.Context.ComparisonScope);
        Assert.Null(initial.Context.Original!.DescriptionSnapshot);
        Assert.Throws<PackageEditValidationException>(() => editor.Edit(Id, new() {
            ContractVersion = 2, ExpectedRevision = initial.Context.EditRevision!,
            Descriptions = [], Severity = 0, MetaData = new() { Title = "New" },
        }, Actor, default));
        Assert.Equal(2, store.ReadPackageStream(Stream, default)!.Count);
        var title = editor.Edit(Id, new() {
            ContractVersion = 2, ExpectedRevision = initial.Context.EditRevision!, Severity = 0, MetaData = new() { Title = "New" },
        }, Actor, default)!;
        Assert.Equal("New", title.State.MetaData!.Title);
        Assert.Equal(0UL, title.State.Severity);
        Assert.Equal(initial.State.Descriptions, title.State.Descriptions);
        var legacy = editor.Read(Id, default)!;
        Assert.Equal(new[] { "metaData.title", "severity" }, legacy.Context.EditableFields);
        var next = editor.Edit(Id, new() {
            ExpectedRevision = legacy.Context.EditRevision!, Severity = 1, MetaData = new() { Title = "Legacy" },
        }, Actor, default)!;
        Assert.Equal("Legacy", next.State.MetaData!.Title);
        Assert.Equal(initial.State.Descriptions, next.State.Descriptions);
    }

    [Theory]
    [InlineData(false, "descriptionLimitExceeded", "metadataSeverityAndDescriptions")]
    [InlineData(true, "descriptionDataUnavailable", "metadataAndSeverity")]
    public async Task Legacy_invalid_snapshots_keep_metadata_writable(bool malformed, string reason, string scope) {
        PackageDescription[] legacy = malformed ? [new(null, "\uD800"), null!] : [new(null, new string('x', 8193))];
        var store = await Seed(legacy);
        var editor = new PackageEditorService(store, Streams);
        var initial = editor.Read(Id, default, 2)!;
        Assert.Equal(reason, initial.Context.DescriptionEdit!.ReadOnlyReason);
        Assert.Null(initial.Context.ReadOnlyReason);
        Assert.Equal(scope, initial.Context.ComparisonScope);
        Assert.Equal(legacy, initial.State.Descriptions);
        Assert.Throws<PackageEditValidationException>(() => editor.Edit(Id, Edit(initial), Actor, default));
        var after = editor.Edit(Id, new() {
            ContractVersion = 2, ExpectedRevision = initial.Context.EditRevision!, Severity = 0,
        }, Actor, default)!;
        Assert.Equal(legacy, after.State.Descriptions);
        Assert.Equal(new[] { "severity" }, after.Context.ModifiedFields);
    }

    [Fact]
    public async Task History_pages_measure_exact_snapshot_bounds_and_reject_corruption_only_on_selected_pages() {
        var limit = new[] { new PackageDescription(null, new string('x', 8156)) };
        var above = new[] { limit[0] with { Description = limit[0].Description + "x" } };
        Assert.Equal(8192, JsonSerializer.SerializeToUtf8Bytes(limit, Web).Length);
        Assert.Equal(8193, JsonSerializer.SerializeToUtf8Bytes(above, Web).Length);
        Assert.Equal(PackageDescriptionEdit.SnapshotStatus.Valid, PackageDescriptionEdit.Inspect(limit, default));
        Assert.Equal(PackageDescriptionEdit.SnapshotStatus.OverLimit, PackageDescriptionEdit.Inspect(above, default));
        Assert.Equal(PackageDescriptionEdit.SnapshotStatus.OverLimit,
            PackageDescriptionEdit.Inspect([new("😀", new string('&', 1370))], default));
        var store = await Seed(limit);
        var appended = Enumerable.Range(1, 101).Select(index => Event(new DescriptionsUpdated(
            [limit[0] with { Description = new string(index % 2 == 0 ? 'x' : 'y', 8156) }],
            Created.AddTicks(index), Actor, Guid.NewGuid()))).ToArray();
        await store.AppendEvents(Stream, new ExpectedStreamVersion(1), appended, default);

        var history = History(store);
        foreach (var size in new[] { 50, 100 }) {
            var page = (await history.GetAsync(Id, null, size, default, 2))!;
            Assert.Equal(size, page.Items.Count);
            Assert.Equal(page.Items[^1].Id, page.NextBefore);
            using var json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(page, Web));
            var snapshotBytes = json.RootElement.GetProperty("items").EnumerateArray().Sum(item => {
                var change = item.GetProperty("descriptionChange");
                return change.GetProperty("before").GetRawText().Length + change.GetProperty("after").GetRawText().Length;
            });
            Assert.Equal(size * 8192 * 2, snapshotBytes);
        }

        await store.AppendEvents(Stream, new ExpectedStreamVersion(102), [
            Event(new DescriptionsUpdated(above, Created.AddTicks(102), Actor, Guid.NewGuid())),
        ], default);
        await Assert.ThrowsAsync<PackageHistoryDescriptionException>(() => history.GetAsync(Id, null, 1, default, 2));
        var brokenEvent = store.ReadPackageStream(Stream, default)![^1].Id;
        Assert.NotEmpty((await history.GetAsync(Id, brokenEvent, 1, default, 2))!.Items);
        await Assert.ThrowsAsync<PackageHistoryUpgradeException>(() => history.GetAsync(Id, brokenEvent, 1, default));
    }

    [Fact]
    public async Task Unavailable_previous_description_evidence_is_explicit() {
        var store = await Seed([new("en", "Original")]);
        await store.AppendEvents(Stream, new ExpectedStreamVersion(1), [
            Event(new UnrecognizedEvent()),
            Event(new DescriptionsUpdated([new("en", "Current")], Created.AddTicks(1), Actor, Guid.NewGuid())),
        ], default);

        var page = (await History(store).GetAsync(Id, null, 1, default, 2))!;
        var change = Assert.Single(page.Items).DescriptionChange!;
        Assert.False(change.PreviousValueAvailable);
        Assert.Null(change.Before);
        Assert.Equal("Current", Assert.Single(change.After).Description);
    }

    [Fact]
    public async Task Separate_creation_severity_append_and_discarded_state_keep_global_read_only_precedence() {
        var retained = await Seed([new("en", "Original")]);
        await retained.AppendEvents(Stream, new ExpectedStreamVersion(1), [
            Event(new PackageDiscarded(Guid.NewGuid(), "Fixture", Actor, Created.AddTicks(1))),
        ], default);
        var editor = new PackageEditorService(retained, Streams);
        var discarded = editor.Read(Id, default, 2)!;
        Assert.Equal("discarded", discarded.Context.DescriptionEdit!.ReadOnlyReason);
        Assert.Empty(discarded.Context.EditableFields);
        Assert.Equal("discarded", Assert.Throws<PackageEditConflictException>(() => editor.Edit(Id, Edit(discarded), Actor, default)).Reason);

        var older = new InMemoryEventStore();
        var creation = Assert.IsType<PackageCreated>(retained.ReadPackageStream(Stream, default)![0].Payload);
        await older.AppendEvents(Stream, ExpectedStreamVersion.NoStream, [Event(creation)], default);
        await older.AppendEvents(Stream, new ExpectedStreamVersion(0), [Event(new SeverityUpdated(7, Created, Actor))], default);
        editor = new PackageEditorService(older, Streams);
        var unverifiable = editor.Read(Id, default, 2)!;
        Assert.Null(unverifiable.Context.EditRevision);
        Assert.Null(unverifiable.Context.ModifiedFields);
        Assert.Equal("originalUnavailable", unverifiable.Context.DescriptionEdit!.ReadOnlyReason);
        Assert.False(unverifiable.Context.Original!.SeverityAvailable);
        Assert.Equal("metadataSeverityAndDescriptions", unverifiable.Context.ComparisonScope);
        Assert.Equal("originalUnavailable", Assert.Throws<PackageEditConflictException>(() =>
            editor.Edit(Id, new() { ContractVersion = 2, ExpectedRevision = new string('A', 64), Descriptions = [] }, Actor, default)).Reason);
        Assert.Equal(2, older.ReadPackageStream(Stream, default)!.Count);
    }

    [Fact]
    public async Task Description_event_serializes_replays_and_keeps_its_snapshot_immutable() {
        var values = new[] { new PackageDescription(null, "<p>retained</p>") };
        var value = new DescriptionsUpdated(values, Created, Actor, Guid.NewGuid());
        values[0] = new("en", "mutated");
        var serializer = new DefaultEventSerializer(Web);
        Assert.Equal("V1.DescriptionsUpdated", serializer.SerializeEvent(value).EventType);
        var restored = JsonSerializer.Deserialize<DescriptionsUpdated>(JsonSerializer.Serialize(value, Web), Web)!;
        Assert.Equal(value.EditOperationId, restored.EditOperationId);
        Assert.Equal(value.UTC, restored.UTC);
        Assert.Equal(value.Actor, restored.Actor);
        Assert.Equal(new PackageDescription(null, "<p>retained</p>"), Assert.Single(restored.Descriptions!));
        var state = new PackageState().When(restored);
        Assert.Equal(Created, state.LastUpdatedUtc);
        state.Descriptions![0] = values[0];
        Assert.Equal("<p>retained</p>", Assert.Single(restored.Descriptions!).Description);

        var store = await Seed(null);
        var editor = new PackageEditorService(store, Streams);
        var initial = editor.Read(Id, default, 2)!;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => editor.Edit(Id, Edit(initial), Actor, cancelled.Token));
        Assert.Throws<PackageEditValidationException>(() => editor.Edit(Id, new() {
            ExpectedRevision = initial.Context.EditRevision!, Descriptions = [],
        }, Actor, default));
        Assert.Equal(2, store.ReadPackageStream(Stream, default)!.Count);
    }

    private static async Task<InMemoryEventStore> Seed(PackageDescription[]? entries, string category = "GeneralSubmission") {
        var store = new InMemoryEventStore();
        await store.AppendEvents(Stream, ExpectedStreamVersion.NoStream, [
            Event(new PackageCreated(Id, category, "source.zip", "https://example.org/source.zip?example=1", "aoi",
                new("GS-001-26", "Original type", "Original title", null, null, null), new(1, 9000), Created,
                entries, [new("001", 7)], Actor)),
            Event(new SeverityUpdated(7, Created, Actor)),
        ], default);
        return store;
    }

    private sealed record UnrecognizedEvent;

    private static NewStreamEvent Event(object payload) => new(Guid.NewGuid(), payload, new());
    private static PackageHistoryService History(InMemoryEventStore store) =>
        new(store, Streams, new InMemoryPipelineRepository(NullLogger<InMemoryPipelineRepository>.Instance));
    private static JsonElement Index(int number) => JsonSerializer.SerializeToElement(number);
    private static PackageDescriptionEditEntryRequest Current(int index) => new() { CurrentIndex = Index(index) };
    private static PackageDescriptionEditEntryRequest Original(int index) => new() { OriginalIndex = Index(index) };
    private static PackageEditRequest Edit(PackageEditorService.Snapshot before, params PackageDescriptionEditEntryRequest[] descriptions) =>
        new() { ContractVersion = 2, ExpectedRevision = before.Context.EditRevision!, Descriptions = descriptions };
}
