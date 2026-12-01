using System.Text.Json;

namespace S100FC.ProductCatalogue;

/// <summary>Compares flattened archive values without crossing process or database boundaries.</summary>
public static class EncArchiveChanges
{
    /// <summary>Reports net changes between the archive state at the scan cursor and the latest state.</summary>
    public static IReadOnlyCollection<string> GetObservedAttributePaths(ArchiveRow row) {
        if (row.Deleted)
            return row.BeforeCode is null ? [] : ["$deleted"];
        var paths = new HashSet<string>(StringComparer.Ordinal);
        AddChangedJsonPaths(paths, "attributes", row.BeforeAttributeBindings, row.AttributeBindings, nested: true);
        AddChangedJsonPaths(paths, "featureBindings", row.BeforeFeatureBindings, row.FeatureBindings, nested: false);
        AddChangedJsonPaths(paths, "informationBindings", row.BeforeInformationBindings, row.InformationBindings, nested: false);
        if (row.BeforeCode is not null && !string.Equals(row.BeforeCode, row.Code, StringComparison.Ordinal))
            paths.Add("$code");
        if (row.GeometryChanged)
            paths.Add("$geometry");
        if (row.BeforeNominalScale != row.NominalScale)
            paths.Add("$compilationscale");
        if (row.BeforeCode is null && paths.Count == 0)
            paths.Add("$feature");
        return paths.OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    private static void AddChangedJsonPaths(ISet<string> paths, string prefix, string? beforeJson, string? afterJson, bool nested) {
        if (string.IsNullOrWhiteSpace(beforeJson) && string.IsNullOrWhiteSpace(afterJson))
            return;
        try {
            using var before = string.IsNullOrWhiteSpace(beforeJson) ? null : JsonDocument.Parse(beforeJson);
            using var after = string.IsNullOrWhiteSpace(afterJson) ? null : JsonDocument.Parse(afterJson);
            Diff(before?.RootElement, after?.RootElement, prefix);
        }
        catch (JsonException exception) {
            throw new InvalidOperationException($"Archive {prefix} is not valid JSON; DPC preserved the watermark.", exception);
        }

        void Diff(JsonElement? before, JsonElement? after, string path) {
            if (JsonEquals(before, after))
                return;
            if (nested && (before?.ValueKind == JsonValueKind.Object || after?.ValueKind == JsonValueKind.Object)) {
                var names = (before?.ValueKind == JsonValueKind.Object ? before.Value.EnumerateObject().Select(p => p.Name) : [])
                    .Concat(after?.ValueKind == JsonValueKind.Object ? after.Value.EnumerateObject().Select(p => p.Name) : [])
                    .Distinct(StringComparer.Ordinal);
                foreach (var name in names)
                    Diff(Property(before, name), Property(after, name), $"{path}.{name}");
            }
            else if (nested && (before?.ValueKind == JsonValueKind.Array || after?.ValueKind == JsonValueKind.Array)) {
                var length = Math.Max(before?.ValueKind == JsonValueKind.Array ? before.Value.GetArrayLength() : 0,
                    after?.ValueKind == JsonValueKind.Array ? after.Value.GetArrayLength() : 0);
                if (length == 0) paths.Add(path);
                for (var index = 0; index < length; index++)
                    Diff(Element(before, index), Element(after, index), $"{path}[{index}]");
            }
            else {
                paths.Add(path);
            }
        }
    }

    private static JsonElement? Property(JsonElement? element, string name) =>
        element?.ValueKind == JsonValueKind.Object && element.Value.TryGetProperty(name, out var value) ? value : null;

    private static JsonElement? Element(JsonElement? element, int index) =>
        element?.ValueKind == JsonValueKind.Array && index < element.Value.GetArrayLength() ? element.Value[index] : null;

    private static bool JsonEquals(JsonElement? left, JsonElement? right) {
        if (!left.HasValue || !right.HasValue) return left.HasValue == right.HasValue;
        if (left.Value.ValueKind != right.Value.ValueKind) return false;
        switch (left.Value.ValueKind) {
            case JsonValueKind.Object:
                var properties = left.Value.EnumerateObject().ToArray();
                return properties.Length == right.Value.EnumerateObject().Count() &&
                    properties.All(property => right.Value.TryGetProperty(property.Name, out var other) && JsonEquals(property.Value, other));
            case JsonValueKind.Array:
                return left.Value.GetArrayLength() == right.Value.GetArrayLength() &&
                    Enumerable.Range(0, left.Value.GetArrayLength()).All(index => JsonEquals(left.Value[index], right.Value[index]));
            case JsonValueKind.String: return left.Value.GetString() == right.Value.GetString();
            case JsonValueKind.Number:
                return left.Value.TryGetDecimal(out var a) && right.Value.TryGetDecimal(out var b)
                    ? a == b : left.Value.GetRawText() == right.Value.GetRawText();
            default: return left.Value.GetRawText() == right.Value.GetRawText();
        }
    }

}
