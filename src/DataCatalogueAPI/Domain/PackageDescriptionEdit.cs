using System.Buffers;
using System.Text;
using System.Text.Json;
using DataCatalague.Api.Models.V1;

namespace DataCatalague.Api.Domain;

internal static class PackageDescriptionEdit
{
    internal const string Field = "descriptions";
    internal const int MaximumEntries = 16;
    internal const int MaximumLanguageLength = 64;
    internal const int MaximumTextLength = 4096;
    internal const int MaximumSnapshotBytes = 8192;
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    internal enum SnapshotStatus { Valid, Malformed, OverLimit }

    internal static SnapshotStatus Inspect(IReadOnlyList<PackageDescription>? entries, CancellationToken token) {
        if (entries is null) { return SnapshotStatus.Valid; }
        var overLimit = entries.Count > MaximumEntries;
        var remainingUnits = MaximumSnapshotBytes;
        foreach (var entry in entries) {
            token.ThrowIfCancellationRequested();
            if (entry?.Description is not { } description ||
                !ValidString(description, null, token) ||
                (entry.Language is { } language && !ValidString(language, null, token))) {
                return SnapshotStatus.Malformed;
            }

            // JSON cannot be shorter than the total UTF-16 length. Skip serialization
            // for large legacy values while still checking whether they are comparable.
            if (!overLimit) {
                remainingUnits -= description.Length;
                if (remainingUnits >= 0) { remainingUnits -= entry.Language?.Length ?? 0; }
                overLimit = remainingUnits < 0;
            }
        }
        return overLimit || JsonSerializer.SerializeToUtf8Bytes(entries, SnapshotJson).Length > MaximumSnapshotBytes
            ? SnapshotStatus.OverLimit : SnapshotStatus.Valid;
    }

    internal static bool Same(IReadOnlyList<PackageDescription>? left, IReadOnlyList<PackageDescription>? right, CancellationToken token) {
        if (ReferenceEquals(left, right)) { return true; }
        var count = left?.Count ?? 0;
        if (count != (right?.Count ?? 0)) { return false; }
        for (var index = 0; index < count; index++) {
            token.ThrowIfCancellationRequested();
            if (left![index] != right![index]) { return false; }
        }
        return true;
    }

    internal static void Validate(IReadOnlyList<PackageDescriptionEditEntryRequest>? entries, CancellationToken token) {
        if (entries is null) { return; }
        if (entries.Count > MaximumEntries) {
            throw new InvalidDataException($"Supply at most {MaximumEntries} description entries.");
        }
        var current = new HashSet<string>(StringComparer.Ordinal);
        var original = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries) {
            token.ThrowIfCancellationRequested();
            if (entry is null) { throw new InvalidDataException("Supply an object for each description entry."); }
            var hasCurrent = entry.CurrentIndex.ValueKind != JsonValueKind.Undefined;
            var hasOriginal = entry.OriginalIndex.ValueKind != JsonValueKind.Undefined;
            if ((hasOriginal && (hasCurrent || entry.HasLanguage || entry.HasText)) ||
                (!hasOriginal && !hasCurrent && (!entry.HasLanguage || !entry.HasText))) {
                throw new InvalidDataException("Supply a currentIndex with optional language and text, an originalIndex alone, or both language and text.");
            }
            if (hasCurrent) { ValidateIndex(entry.CurrentIndex, current); }
            if (hasOriginal) { ValidateIndex(entry.OriginalIndex, original); }
            if (entry.Language is { } language && (language.Length is 0 or > MaximumLanguageLength ||
                !ValidString(language, static rune => !Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune), token))) {
                throw new InvalidDataException("Supply null or a valid language of at most 64 UTF-16 code units without whitespace or control characters.");
            }
            if (entry.HasText && (entry.Text is not { } content || content.Length > MaximumTextLength ||
                string.IsNullOrWhiteSpace(content) ||
                !ValidString(content, static rune => !Rune.IsControl(rune) || rune.Value is 9 or 10 or 13, token))) {
                throw new InvalidDataException("Supply nonblank text of at most 4096 UTF-16 code units with valid Unicode and only TAB, LF or CR controls.");
            }
        }
    }

    private static void ValidateIndex(JsonElement value, HashSet<string> indices) {
        var digits = value.GetRawText();
        if (value.ValueKind != JsonValueKind.Number || !digits.All(char.IsAsciiDigit) || !indices.Add(digits)) {
            throw new InvalidDataException("Supply distinct nonnegative decimal integer indices.");
        }
    }

    internal static PackageDescription[] Resolve(IReadOnlyList<PackageDescriptionEditEntryRequest> edits,
        IReadOnlyList<PackageDescription>? current, IReadOnlyList<PackageDescription>? original) {
        var result = new PackageDescription[edits.Count];
        for (var index = 0; index < edits.Count; index++) {
            var edit = edits[index];
            if (edit.OriginalIndex.ValueKind != JsonValueKind.Undefined) {
                result[index] = ReadEntry(original, edit.OriginalIndex);
                continue;
            }

            var retained = edit.CurrentIndex.ValueKind == JsonValueKind.Undefined ? null : ReadEntry(current, edit.CurrentIndex);
            result[index] = new PackageDescription(edit.HasLanguage ? edit.Language : retained?.Language,
                edit.HasText ? Encode(edit.Text!) : retained!.Description);
        }
        return result;
    }

    private static PackageDescription ReadEntry(IReadOnlyList<PackageDescription>? entries, JsonElement index) {
        if (!index.TryGetInt32(out var position) || entries is null || position >= entries.Count) {
            throw new InvalidDataException("A description index is outside the referenced snapshot.");
        }
        return entries[position];
    }

    private static string Encode(string text) {
        var result = new StringBuilder(text.Length);
        foreach (var character in text) {
            switch (character) {
                case '&': result.Append("&amp;"); break;
                case '<': result.Append("&lt;"); break;
                case '>': result.Append("&gt;"); break;
                default: result.Append(character); break;
            }
        }
        return result.ToString();
    }

    private static bool ValidString(string value, Func<Rune, bool>? permitted, CancellationToken token) {
        var remaining = value.AsSpan();
        var nextCancellationCheck = remaining.Length - 4096;
        while (!remaining.IsEmpty) {
            if (remaining.Length <= nextCancellationCheck) {
                token.ThrowIfCancellationRequested();
                nextCancellationCheck = remaining.Length - 4096;
            }
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                (permitted is not null && !permitted(rune))) { return false; }
            remaining = remaining[consumed..];
        }
        return true;
    }
}
