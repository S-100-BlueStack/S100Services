using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging;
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
        await Assert.ThrowsAsync<EncExchangeSetVersion.VersionVerificationException>(() => EncExchangeSetVersion.VerifyAsync(archive, plan with { Edition = 5 }, default));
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
        await Assert.ThrowsAsync<EncExchangeSetVersion.VersionVerificationException>(() => EncExchangeSetVersion.VerifyAsync(archive, plan with { Edition = 4 }, default));
    }

    /// <summary>Reports the encoded S-57 edition even if the dataset name and edition both disagree with the reservation.</summary>
    [Fact]
    public async Task S57MismatchReportsAllVersionFields() {
        var descriptive = Record('L', "0000", [0x1e]);
        var dsid = new byte[] { 10, 1, 0, 0, 0, 1, 5 }.Concat(Encoding.ASCII.GetBytes("DK51143F.000\u001f1\u001f0\u001f\u001e")).ToArray();
        using var archive = Archive("ENC_ROOT/DK51142F.000", [.. descriptive, .. Record('D', "DSID", dsid)]);
        var logger = new VersionLogger();
        var plan = Plan("S57", "DK51142F", 2);
        var error = await Assert.ThrowsAsync<EncExchangeSetVersion.VersionVerificationException>(() => EncExchangeSetVersion.VerifyAsync(archive, plan, default, logger, Guid.NewGuid()));
        Assert.Equal("The S-57 cell identification does not match the reserved name, edition and update.", EncExchangeSetVersion.SafeFailureDetail(error));
        Assert.Contains("ExpectedEdition: 2", logger.Message);
        Assert.Contains("EncodedDatasetName: DK51143F.000", logger.Message);
        Assert.Contains("EncodedEdition: 1", logger.Message);
        Assert.Contains("EncodedUpdate: 0", logger.Message);
    }

    /// <summary>Truncated DSID fields name the missing field, not arbitrary binary or YAML content.</summary>
    [Fact]
    public async Task MissingEditionReportsItsSubfield() {
        var descriptive = Record('L', "0000", [0x1e]);
        var dsid = new byte[] { 10, 1, 0, 0, 0, 1, 5 }.Concat(Encoding.ASCII.GetBytes("DK51142F.000\u001f\u001f0\u001f\u001e")).ToArray();
        using var archive = Archive("ENC_ROOT/DK51142F.000", [.. descriptive, .. Record('D', "DSID", dsid)]);
        var error = await Assert.ThrowsAsync<EncExchangeSetVersion.VersionVerificationException>(() => EncExchangeSetVersion.VerifyAsync(archive, Plan("S57", "DK51142F", 2), default));
        Assert.Equal("Missing or empty S-57 DSID subfield EDTN.", EncExchangeSetVersion.SafeFailureDetail(error));
    }

    /// <summary>Untrusted parser messages are not returned as diagnostics.</summary>
    [Fact]
    public void UnknownParserMessageIsNotLogged() => Assert.Equal("Invalid or corrupt compiled exchange set.",
        EncExchangeSetVersion.SafeFailureDetail(new InvalidDataException("password=do-not-log")));

    /// <summary>Only deterministic rejections and exhausted attempts are terminal.</summary>
    [Theory]
    [InlineData(1, JobFailureCode.ResultRejected, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.ExecutionNotImplemented, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.ExecutionFailed, ScheduledJobState.Pending)]
    [InlineData(3, JobFailureCode.ExecutionFailed, ScheduledJobState.Failed)]
    public void FailurePolicyPreservesTransientRetries(int attempt, JobFailureCode failure, ScheduledJobState expected) =>
        Assert.Equal(expected, ScheduledJobRepository.GetFailureState(attempt, 3, failure));

    private sealed class VersionLogger : ILogger
    {
        internal string Message { get; private set; } = string.Empty;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Message = formatter(state, exception);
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
