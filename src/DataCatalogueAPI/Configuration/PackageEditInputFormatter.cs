using System.Buffers;
using System.Text;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace DataCatalague.Api.Configuration;

/// <summary>Reads the Package edit wire format without losing duplicate keys, nulls or integer precision.</summary>
internal sealed class PackageEditInputFormatter : InputFormatter
{
    internal const int MaximumBodyBytes = 16 * 1024;
    internal const int MaximumVersion2BodyBytes = 64 * 1024;
    private static readonly JsonSerializerOptions EntryJson = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public PackageEditInputFormatter() {
        this.SupportedMediaTypes.Add("application/json");
    }

    protected override bool CanReadType(Type type) => type == typeof(PackageEditRequest);

    public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context) {
        var request = context.HttpContext.Request;
        try {
            var version = PackageEditContract.Read(request.Query)
                ?? throw new InvalidDataException("Supply contractVersion once as 1 or 2.");
            var limit = version == 2 ? MaximumVersion2BodyBytes : MaximumBodyBytes;
            if (request.ContentLength > limit) {
                throw new InvalidDataException($"Package edit requests are limited to {limit} bytes.");
            }

            var body = new byte[limit + 1];
            var size = await request.Body.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, cancellationToken: request.HttpContext.RequestAborted);
            if (size > limit) {
                throw new InvalidDataException($"Package edit requests are limited to {limit} bytes.");
            }

            // Reject invalid UTF-8 before JSON decoding can substitute replacement characters.
            StrictUtf8.GetCharCount(body.AsSpan(0, size));
            using var json = JsonDocument.Parse(body.AsMemory(0, size), new JsonDocumentOptions { MaxDepth = 4 });
            return await InputFormatterResult.SuccessAsync(Parse(json.RootElement, version));
        }
        catch (InvalidDataException exception) {
            context.ModelState.TryAddModelError(context.ModelName, exception.Message);
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or InvalidOperationException) {
            context.ModelState.TryAddModelError(context.ModelName, "Supply valid UTF-8 JSON with valid Unicode strings.");
        }

        return await InputFormatterResult.FailureAsync();
    }

    private static PackageEditRequest Parse(JsonElement root, int version) {
        string? revision = null;
        var metadata = new PackageEditMetadataRequest();
        ulong? severity = null;
        IReadOnlyList<PackageDescriptionEditEntryRequest>? descriptions = null;
        foreach (var property in ObjectProperties(root)) {
            switch (property.Name) {
                case "expectedRevision":
                    revision = ReadText(property.Value, 64);
                    break;
                case "metaData":
                    metadata = ReadMetadata(property.Value);
                    break;
                case "severity":
                    if (property.Value.ValueKind != JsonValueKind.Number ||
                        !property.Value.GetRawText().All(char.IsAsciiDigit) ||
                        !property.Value.TryGetUInt64(out var number)) {
                        throw new InvalidDataException("Severity must be a JSON uint64 integer.");
                    }
                    severity = number;
                    break;
                case "descriptions" when version == 2:
                    descriptions = ReadDescriptions(property.Value);
                    break;
                default:
                    throw new InvalidDataException(version == 2
                        ? "Supply only expectedRevision, metaData, severity and descriptions."
                        : "Supply only expectedRevision, metaData and severity.");
            }
        }

        if (revision is not { Length: 64 } || revision.Any(character => character is not (>= '0' and <= '9' or >= 'A' and <= 'F'))) {
            throw new InvalidDataException("Supply a valid expectedRevision.");
        }
        if (metadata.Changes.Count == 0 && severity is null && descriptions is null) {
            throw new InvalidDataException("Supply at least one editable field.");
        }
        return new PackageEditRequest(descriptions) {
            ExpectedRevision = revision, MetaData = metadata, SeverityChange = severity, ContractVersion = version,
        };
    }

    private static IReadOnlyList<PackageDescriptionEditEntryRequest> ReadDescriptions(JsonElement value) {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > PackageDescriptionEdit.MaximumEntries) {
            throw new InvalidDataException($"Supply a descriptions array of at most {PackageDescriptionEdit.MaximumEntries} entries.");
        }
        var entries = new List<PackageDescriptionEditEntryRequest>(value.GetArrayLength());
        foreach (var item in value.EnumerateArray()) {
            foreach (var property in ObjectProperties(item)) {
                if (property.Name is not ("currentIndex" or "originalIndex" or "language" or "text")) {
                    throw new InvalidDataException("Supply only currentIndex, originalIndex, language and text in a description entry.");
                }
            }
            entries.Add(item.Deserialize<PackageDescriptionEditEntryRequest>(EntryJson)!);
        }
        return entries;
    }

    private static PackageEditMetadataRequest ReadMetadata(JsonElement element) {
        var metadata = new PackageEditMetadataRequest();
        foreach (var property in ObjectProperties(element)) {
            var (field, limit) = property.Name switch {
                "title" => (PackageMetadataEdit.Title, 512),
                "type" => (PackageMetadataEdit.Type, 128),
                "source" => (PackageMetadataEdit.Source, 512),
                "refId" => (PackageMetadataEdit.RefId, 256),
                _ => throw new InvalidDataException("Supply only title, type, source and refId in metaData."),
            };

            metadata.Changes.Add(field, property.Value.ValueKind == JsonValueKind.Null ? null : ReadText(property.Value, limit));
        }
        return metadata;
    }

    private static IEnumerable<JsonProperty> ObjectProperties(JsonElement element) {
        if (element.ValueKind != JsonValueKind.Object) { throw new InvalidDataException("Supply a JSON object."); }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject()) {
            if (!names.Add(property.Name)) { throw new InvalidDataException("Duplicate field names are not allowed."); }
            yield return property;
        }
    }

    private static string ReadText(JsonElement element, int limit) {
        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } value ||
            value.Length > limit || string.IsNullOrWhiteSpace(value)) {
            throw new InvalidDataException($"Supply a nonblank string of at most {limit} UTF-16 code units.");
        }

        var remaining = value.AsSpan();
        while (!remaining.IsEmpty) {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done || Rune.IsControl(rune)) {
                throw new InvalidDataException("Strings must contain valid Unicode without control characters.");
            }
            remaining = remaining[consumed..];
        }

        return value;
    }
}
