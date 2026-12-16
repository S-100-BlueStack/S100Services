using System.Buffers;
using System.Text;

namespace DataCatalague.Api.Domain;

internal static class PackageIdList
{
    internal const int MaximumIds = 200;
    internal const int MaximumIdLength = 200;

    internal static bool IsValidId(string? id) {
        if (string.IsNullOrWhiteSpace(id) || id.Length > MaximumIdLength || id != id.Trim()
            || id.Contains("::", StringComparison.Ordinal)) {
            return false;
        }

        var remaining = id.AsSpan();
        while (!remaining.IsEmpty) {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done || Rune.IsControl(rune)) {
                return false;
            }
            remaining = remaining[consumed..];
        }
        return true;
    }
}