using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks that the compiler encoded the reserved member version rather than only naming its output correctly.</summary>
internal static class EncExchangeSetVersion
{
    internal static async Task VerifyAsync(Stream exchangeSet, EncMemberPlan plan, CancellationToken token) {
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
            if (matches is not [var dataset] || !Matches(ReadElement(dataset, "editionNumber"), plan.Edition) ||
                !Matches(ReadElement(dataset, "updateNumber"), plan.Update))
                throw new InvalidDataException("S-101 discovery metadata does not match the reserved edition and update.");
            return;
        }

        // S-57 ISO/IEC 8211 starts with the descriptive record followed by dataset information.
        // DSID starts with RCNM (1), RCID (4), EXPP (1) and INTU (1), followed by delimited ASCII fields.
        var cell = archive.Entries.Where(entry => NormalizePath(entry).StartsWith("ENC_ROOT/", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(FileName(NormalizePath(entry)), $"{plan.DatasetName}.{plan.Update:000}", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (cell is not [{ Length: > 0 and <= 256 * 1024 * 1024 } entry])
            throw new InvalidDataException("Missing or ambiguous S-57 cell.");
        await using var stream = entry.Open();
        var description = await ReadIsoRecordAsync(stream, token);
        if (description[6] != (byte)'L')
            throw new InvalidDataException("The S-57 cell is missing its ISO 8211 descriptive record.");
        var data = await ReadIsoRecordAsync(stream, token);
        var field = ReadDatasetIdentification(data);
        var cellName = ReadAsciiSubfield(ref field);
        if (!(string.Equals(cellName, $"{plan.DatasetName}.{plan.Update:000}", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cellName, plan.DatasetName, StringComparison.OrdinalIgnoreCase)) ||
            !Matches(ReadAsciiSubfield(ref field), plan.Edition) || !Matches(ReadAsciiSubfield(ref field), plan.Update))
            throw new InvalidDataException("The S-57 cell identification does not match the reserved name, edition and update.");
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
        catch (InvalidDataException) {
            return false;
        }
    }

    private static ZipArchiveEntry RequireOne(ZipArchive archive, string path, int maxLength) {
        var entries = archive.Entries.Where(entry => string.Equals(NormalizePath(entry), path, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (entries is not [var single] || single.Length <= 0 || single.Length > maxLength)
            throw new InvalidDataException("The exchange catalogue is missing, oversized or ambiguous.");
        return single;
    }

    private static async Task<byte[]> ReadIsoRecordAsync(Stream stream, CancellationToken token) {
        var leader = new byte[24];
        await stream.ReadExactlyAsync(leader, token);
        var length = ReadDecimal(leader.AsSpan(0, 5));
        if (length <= leader.Length)
            throw new InvalidDataException("Invalid ISO 8211 record length.");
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
            throw new InvalidDataException("Invalid S-57 record directory.");

        var width = tagWidth + lengthWidth + positionWidth;
        var directory = record.AsSpan(24, fieldArea - 25);
        if (directory.Length % width != 0)
            throw new InvalidDataException("Invalid S-57 record directory length.");

        for (var offset = 0; offset < directory.Length; offset += width) {
            var entry = directory.Slice(offset, width);
            if (!entry[..tagWidth].SequenceEqual("DSID"u8))
                continue;
            var length = ReadDecimal(entry.Slice(tagWidth, lengthWidth));
            var position = fieldArea + ReadDecimal(entry.Slice(tagWidth + lengthWidth, positionWidth));
            if (length < 8 || position > record.Length - length)
                throw new InvalidDataException("Invalid S-57 dataset identification length.");
            return record.AsSpan(position + 7, length - 7);
        }
        throw new InvalidDataException("Missing S-57 dataset identification field.");
    }

    private static string ReadAsciiSubfield(ref ReadOnlySpan<byte> field) {
        var end = field.IndexOf((byte)0x1f);
        if (end <= 0)
            throw new InvalidDataException("Missing S-57 version subfield.");
        var value = Encoding.ASCII.GetString(field[..end]);
        field = field[(end + 1)..];
        return value;
    }

    private static int ReadDecimal(ReadOnlySpan<byte> digits) {
        var value = 0;
        foreach (var digit in digits) {
            if (digit is < (byte)'0' or > (byte)'9')
                throw new InvalidDataException("Invalid ISO 8211 decimal field.");
            value = checked(value * 10 + digit - (byte)'0');
        }
        return value;
    }

    private static bool Matches(string? raw, int expected) =>
        int.TryParse(raw?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value == expected;

    private static string NormalizePath(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');
    private static string FileName(string? value) {
        var path = value?.Replace('\\', '/') ?? "";
        return path[(path.LastIndexOf('/') + 1)..];
    }
    private static string? ReadElement(XElement element, string name) =>
        element.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value.Trim();
}
