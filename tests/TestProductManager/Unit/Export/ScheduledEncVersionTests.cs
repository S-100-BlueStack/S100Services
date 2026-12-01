using System.IO.Compression;
using System.Text;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Scheduling;

namespace TestProductCatalogueAPI.Unit.Export;

/// <summary>Exercises the metadata fence against intentionally different encoded and reserved editions.</summary>
public sealed class ScheduledEncVersionTests
{
    /// <summary>Checks an S-101 exchange catalogue and rejects a different reserved edition.</summary>
    [Fact]
    public async Task S101CatalogueVersionMustMatch() {
        var bytes = Encoding.UTF8.GetBytes("""
            <exchange><S100_DatasetDiscoveryMetadata><fileName>101DK005ESBJG.000</fileName>
            <editionNumber>4</editionNumber><updateNumber>0</updateNumber></S100_DatasetDiscoveryMetadata></exchange>
            """);
        using var archive = Archive("S100_ROOT/CATALOG.XML", bytes);
        var plan = Plan("S101", "101DK005ESBJG", 4);

        await EncExchangeSetVersion.VerifyAsync(archive, plan, default);
        archive.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => EncExchangeSetVersion.VerifyAsync(archive, plan with { Edition = 5 }, default));
    }

    /// <summary>Uses the actual S-57 DSID encoded edition even when the file name is correct.</summary>
    [Fact]
    public async Task S57DatasetIdentificationMustMatch() {
        var descriptive = Record('L', "0000", [0x1e]);
        var dsid = new byte[] { 10, 1, 0, 0, 0, 1, 5 }.Concat(Encoding.ASCII.GetBytes("DK5ESBJG.000\u001f7\u001f0\u001f\u001e")).ToArray();
        using var archive = Archive("ENC_ROOT/DK5ESBJG.000", [.. descriptive, .. Record('D', "DSID", dsid)]);
        var plan = Plan("S57", "DK5ESBJG", 7);

        await EncExchangeSetVersion.VerifyAsync(archive, plan, default);
        archive.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => EncExchangeSetVersion.VerifyAsync(archive, plan with { Edition = 4 }, default));
    }

    private static EncMemberPlan Plan(string specification, string name, int edition) =>
        new(Guid.NewGuid(), "101DK005ESBJG", name, specification, Guid.NewGuid(), edition - 1, 0, edition, 0,
            Convert.ToBase64String(new byte[8]), DateTimeOffset.UtcNow, null);

    private static MemoryStream Archive(string path, byte[] bytes) {
        var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true)) {
            using var entry = zip.CreateEntry(path).Open();
            entry.Write(bytes);
        }
        archive.Position = 0;
        return archive;
    }

    private static byte[] Record(char identifier, string tag, byte[] field) {
        const int address = 35;
        var leader = Encoding.ASCII.GetBytes(new string(' ', 24));
        Encoding.ASCII.GetBytes((address + field.Length).ToString("00000")).CopyTo(leader, 0);
        leader[6] = (byte)identifier;
        Encoding.ASCII.GetBytes(address.ToString("00000")).CopyTo(leader, 12);
        Encoding.ASCII.GetBytes("3304").CopyTo(leader, 20);
        return [.. leader, .. Encoding.ASCII.GetBytes($"{tag}{field.Length:000}000"), 0x1e, .. field];
    }
}
