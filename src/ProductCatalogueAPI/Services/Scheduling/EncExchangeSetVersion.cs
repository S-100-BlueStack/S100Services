using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ProductCatalogue.Contracts;
using Microsoft.Extensions.Logging;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks that the compiler encoded the reserved member version rather than only naming its output correctly.</summary>
internal static class EncExchangeSetVersion
{
    /// <summary>Verifies the encoded dataset identity and logs only bounded version metadata, not dataset contents.</summary>
    /// <param name="exchangeSet">Seekable ZIP input owned by the caller.</param>
    /// <param name="plan">Immutable reserved member identity.</param>
    /// <param name="token">Cancels the verification read.</param>
    /// <param name="logger">Optional diagnostic logger for expected and encoded versions.</param>
    /// <param name="jobId">Job identifier used to correlate the verification with its receipt.</param>
    internal static async Task VerifyAsync(Stream exchangeSet, EncMemberPlan plan, CancellationToken token, ILogger? logger = null, Guid? jobId = null) {
        using var archive = new ZipArchive(exchangeSet, ZipArchiveMode.Read, leaveOpen: true);
        if (plan.Specification == "S101") {
            var catalogue = RequireOne(archive, "S100_ROOT/CATALOG.XML", 8 * 1024 * 1024);
            await using var input = catalogue.Open();
            using var reader = XmlReader.Create(input, new XmlReaderSettings {
                Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024
            });
            var xml = await XDocument.LoadAsync(reader, LoadOptions.None, token);
            var expectedFile = $"{plan.DatasetName}.{plan.Update:000}";
            var matches = xml.Descendants().Where(node => node.Name.LocalName == "S100_DatasetDiscoveryMetadata" &&
                string.Equals(FileName(ReadElement(node, "fileName")), expectedFile, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches is not [var dataset])
                throw new VersionVerificationException("S-101 discovery metadata does not match the reserved dataset filename.");
            var actualEdition = ParseVersion(ReadElement(dataset, "editionNumber"));
            var actualUpdate = ParseVersion(ReadElement(dataset, "updateNumber"));
            LogVersion(logger, jobId, plan, expectedFile, actualEdition, actualUpdate);
            if (actualEdition != plan.Edition || actualUpdate != plan.Update)
                throw new VersionVerificationException("S-101 discovery metadata does not match the reserved edition and update.");
            return;
        }

        // S-57 ISO/IEC 8211 starts with the descriptive record followed by dataset information.
        // DSID starts with RCNM (1), RCID (4), EXPP (1) and INTU (1), followed by delimited ASCII fields.
        var cell = archive.Entries.Where(entry => NormalizePath(entry).StartsWith("ENC_ROOT/", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(FileName(NormalizePath(entry)), $"{plan.DatasetName}.{plan.Update:000}", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (cell is not [{ Length: > 0 and <= 256 * 1024 * 1024 } entry])
            throw new VersionVerificationException("Missing or ambiguous S-57 cell.");
        await using var stream = entry.Open();
        var description = await ReadIsoRecordAsync(stream, token);
        if (description[6] != (byte)'L')
            throw new VersionVerificationException("The S-57 cell is missing its ISO 8211 descriptive record.");
        var data = await ReadIsoRecordAsync(stream, token);
        var field = ReadDatasetIdentification(data);
        var cellName = ReadAsciiSubfield(ref field, "DSNM");
        // Read all three fields before comparing, so a name mismatch does not hide the encoded edition or update.
        var edition = ParseVersion(ReadAsciiSubfield(ref field, "EDTN"));
        var update = ParseVersion(ReadAsciiSubfield(ref field, "UPDN"));
        LogVersion(logger, jobId, plan, cellName, edition, update);
        if (!(string.Equals(cellName, $"{plan.DatasetName}.{plan.Update:000}", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cellName, plan.DatasetName, StringComparison.OrdinalIgnoreCase)) || edition != plan.Edition || update != plan.Update)
            throw new VersionVerificationException("The S-57 cell identification does not match the reserved name, edition and update.");
    }

    /// <summary>Confirms the separately persisted signature belongs to the exact S-101 exchange set.</summary>
    internal static async Task<bool> HasSignatureAsync(Stream exchangeSet, byte[] expectedHash, CancellationToken token) {
        using var archive = new ZipArchive(exchangeSet, ZipArchiveMode.Read, leaveOpen: true);
        try {
            var signature = RequireOne(archive, "S100_ROOT/CATALOG.SIGN", 8 * 1024 * 1024);
            await using var input = signature.Open();
            var hash = await SHA256.HashDataAsync(input, token);
            return CryptographicOperations.FixedTimeEquals(expectedHash, hash);
        }
        catch (Exception exception) when (exception is InvalidDataException or VersionVerificationException) {
            return false;
        }
    }

    private static ZipArchiveEntry RequireOne(ZipArchive archive, string path, int maxLength) {
        var entries = archive.Entries.Where(entry => string.Equals(NormalizePath(entry), path, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (entries is not [var single] || single.Length <= 0 || single.Length > maxLength)
            throw new VersionVerificationException("The exchange catalogue is missing, oversized or ambiguous.");
        return single;
    }

    private static async Task<byte[]> ReadIsoRecordAsync(Stream stream, CancellationToken token) {
        var leader = new byte[24];
        await stream.ReadExactlyAsync(leader, token);
        var length = ReadDecimal(leader.AsSpan(0, 5));
        if (length <= leader.Length)
            throw new VersionVerificationException("Invalid ISO 8211 record length.");
        var record = new byte[length];
        leader.CopyTo(record, 0);
        await stream.ReadExactlyAsync(record.AsMemory(leader.Length), token);
        return record;
    }

    private static ReadOnlySpan<byte> ReadDatasetIdentification(byte[] record) {
        var leader = record.AsSpan(0, 24);
        var fieldArea = ReadDecimal(leader.Slice(12, 5));
        var lengthWidth = ReadDecimal(leader.Slice(20, 1));
        var positionWidth = ReadDecimal(leader.Slice(21, 1));
        var tagWidth = ReadDecimal(leader.Slice(23, 1));
        if (fieldArea <= 24 || fieldArea >= record.Length || record[fieldArea - 1] != 0x1e ||
            tagWidth != 4 || lengthWidth is < 1 or > 5 || positionWidth is < 1 or > 5)
            throw new VersionVerificationException("Invalid S-57 record directory.");

        var width = tagWidth + lengthWidth + positionWidth;
        var directory = record.AsSpan(24, fieldArea - 25);
        if (directory.Length % width != 0)
            throw new VersionVerificationException("Invalid S-57 record directory length.");

        for (var offset = 0; offset < directory.Length; offset += width) {
            var entry = directory.Slice(offset, width);
            if (!entry[..tagWidth].SequenceEqual("DSID"u8))
                continue;
            var length = ReadDecimal(entry.Slice(tagWidth, lengthWidth));
            var position = fieldArea + ReadDecimal(entry.Slice(tagWidth + lengthWidth, positionWidth));
            if (length < 8 || position > record.Length - length)
                throw new VersionVerificationException("Invalid S-57 dataset identification length.");
            return record.AsSpan(position + 7, length - 7);
        }
        throw new VersionVerificationException("Missing S-57 dataset identification field.");
    }

    /// <summary>Reads one mandatory variable-length DSID subfield and identifies malformed fields without logging their contents.</summary>
    private static string ReadAsciiSubfield(ref ReadOnlySpan<byte> field, string subfieldName) {
        var end = field.IndexOf((byte)0x1f);
        if (end <= 0)
            throw new VersionVerificationException($"Missing or empty S-57 DSID subfield {subfieldName}.");
        var value = Encoding.ASCII.GetString(field[..end]);
        field = field[(end + 1)..];
        return value;
    }

    private static int ReadDecimal(ReadOnlySpan<byte> digits) {
        var value = 0;
        foreach (var digit in digits) {
            if (digit is < (byte)'0' or > (byte)'9')
                throw new VersionVerificationException("Invalid ISO 8211 decimal field.");
            value = checked(value * 10 + digit - (byte)'0');
        }
        return value;
    }

    /// <summary>Parses a version without exposing malformed or arbitrary field contents in diagnostics.</summary>
    private static int? ParseVersion(string? raw) =>
        int.TryParse(raw?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Reports the actual encoded version while withholding arbitrary non-dataset text from untrusted artifacts.</summary>
    private static void LogVersion(ILogger? logger, Guid? jobId, EncMemberPlan plan, string name, int? edition, int? update) {
        var validName = name.Length is > 0 and <= 68 && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-');
        var actualName = validName ? name : "[invalid dataset name]";
        logger?.LogInformation("ENC compiled version inspected. JobId: {JobId}. Specification: {Specification}. ExpectedDatasetName: {ExpectedDatasetName}. ExpectedEdition: {ExpectedEdition}. ExpectedUpdate: {ExpectedUpdate}. EncodedDatasetName: {EncodedDatasetName}. EncodedEdition: {EncodedEdition}. EncodedUpdate: {EncodedUpdate}.",
            jobId, plan.Specification, plan.DatasetName, plan.Edition, plan.Update, actualName, edition, update);
    }

    /// <summary>Distinguishes verifier-owned messages from arbitrary exception text emitted by ZIP or XML implementations.</summary>
    /// <param name="message">A fixed diagnostic from this verifier, not raw dataset data.</param>
    internal sealed class VersionVerificationException(string message) : IOException(message) { }

    /// <summary>Returns only verifier-owned diagnostics, excluding exception text from ZIP, XML or stream implementations.</summary>
    /// <param name="exception">Failure during compiled version verification.</param>
    /// <returns>A fixed safe explanation or a generic parser classification.</returns>
    internal static string SafeFailureDetail(Exception exception) => exception switch {
        VersionVerificationException verification => verification.Message,
        EndOfStreamException => "Unexpected end of compiled dataset.",
        XmlException => "Invalid exchange catalogue XML.",
        InvalidDataException => "Invalid or corrupt compiled exchange set.",
        _ => "Unable to read compiled version metadata."
    };

    private static string NormalizePath(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');
    private static string FileName(string? value) {
        var path = value?.Replace('\\', '/') ?? "";
        return path[(path.LastIndexOf('/') + 1)..];
    }
    private static string? ReadElement(XElement element, string name) =>
        element.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value.Trim();
}
