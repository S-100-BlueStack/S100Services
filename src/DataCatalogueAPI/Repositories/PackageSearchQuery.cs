using DataCatalague.Api.Domain;
using System.Buffers;
using System.Text;

namespace DataCatalague.Api.Repositories;

internal static class PackageSearchQuery
{
    internal static bool TryNormalize(string raw, out string? normalized) {
        normalized = null;
        if (raw.Length > 200) { return false; }

        var remaining = raw.AsSpan();
        while (!remaining.IsEmpty) {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done || Rune.IsControl(rune)) {
                return false;
            }
            remaining = remaining[consumed..];
        }

        normalized = raw.Trim();
        return true;
    }

    internal static bool Matches(string id, PackageMetaData? metadata, string query) =>
        string.Equals(id, query, StringComparison.Ordinal)
        || Contains(metadata?.ShortId, query)
        || Contains(metadata?.Title, query)
        || Contains(metadata?.RefId, query)
        || Contains(metadata?.Source, query);

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}
