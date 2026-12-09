using System.IO.Compression;
using System.Security.Cryptography;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks required exchange-set files and detached signature identity without interpreting nautical dataset contents.</summary>
internal static class EncExchangeSetIntegrity
{
    private const int MaximumCatalogueBytes = 8 * 1024 * 1024;

    /// <summary>Checks that exactly one non-empty, bounded S-101 exchange catalogue is present. XML semantics belong to validation.</summary>
    /// <param name="exchangeSet">Seekable ZIP input owned by the caller.</param>
    /// <returns>True when the required catalogue file is present.</returns>
    internal static bool HasRequiredCatalogue(Stream exchangeSet) {
        using var archive = new ZipArchive(exchangeSet, ZipArchiveMode.Read, leaveOpen: true);
        return FindSingleCatalogueEntry(archive, "S100_ROOT/CATALOG.XML") is not null;
    }

    /// <summary>Confirms the separately persisted signature belongs to the exact S-101 exchange set, without validating its cryptographic content.</summary>
    /// <param name="exchangeSet">Seekable ZIP input owned by the caller.</param>
    /// <param name="expectedHash">SHA-256 of the separately submitted signature artifact.</param>
    /// <param name="token">Cancels the signature read.</param>
    /// <returns>True when exactly one bounded signature exists and its digest matches.</returns>
    internal static async Task<bool> HasSignatureAsync(Stream exchangeSet, byte[] expectedHash, CancellationToken token) {
        try {
            using var archive = new ZipArchive(exchangeSet, ZipArchiveMode.Read, leaveOpen: true);
            var signature = FindSingleCatalogueEntry(archive, "S100_ROOT/CATALOG.SIGN");
            if (signature is null)
                return false;
            await using var input = signature.Open();
            var hash = await SHA256.HashDataAsync(input, token);
            return CryptographicOperations.FixedTimeEquals(expectedHash, hash);
        }
        catch (InvalidDataException) {
            return false;
        }
    }

    /// <summary>Rejects missing, duplicate, empty and oversized required catalogue files, including legacy Windows ZIP separators.</summary>
    /// <param name="archive">Exchange-set archive.</param>
    /// <param name="path">Exact required root-relative path.</param>
    /// <returns>The single acceptable entry or null.</returns>
    private static ZipArchiveEntry? FindSingleCatalogueEntry(ZipArchive archive, string path) {
        var entries = archive.Entries.Where(entry => string.Equals(entry.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return entries is [var entry] && entry.Length is > 0 and <= MaximumCatalogueBytes ? entry : null;
    }
}
