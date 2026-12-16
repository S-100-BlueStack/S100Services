using System.IO.Compression;
using System.Security.Cryptography;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Artifacts;
using ProductCatalogueAPI.Services.Scheduling;

namespace TestProductCatalogueAPI.Unit.Export;

/// <summary>Exercises the API's artifact integrity boundary without parsing dataset metadata.</summary>
public sealed class ScheduledEncArtifactIntegrityTests
{
    /// <summary>The required catalogue check treats its contents as opaque.</summary>
    [Fact]
    public void RequiredCatalogueDoesNotParseXml() {
        using var archive = Archive(("S100_ROOT/CATALOG.XML", "opaque catalogue"u8.ToArray()));
        Assert.True(EncExchangeSetIntegrity.HasRequiredCatalogue(archive));
    }

    /// <summary>Missing, empty and duplicate catalogues remain invalid.</summary>
    [Fact]
    public void RequiredCatalogueRejectsMissingEmptyAndDuplicateEntries() {
        using var missing = Archive(("S100_ROOT/other.xml", [1]));
        using var empty = Archive(("S100_ROOT/CATALOG.XML", []));
        using var duplicate = Archive(("S100_ROOT/CATALOG.XML", [1]), ("S100_ROOT/catalog.xml", [2]));
        Assert.False(EncExchangeSetIntegrity.HasRequiredCatalogue(missing));
        Assert.False(EncExchangeSetIntegrity.HasRequiredCatalogue(empty));
        Assert.False(EncExchangeSetIntegrity.HasRequiredCatalogue(duplicate));
    }

    /// <summary>Detached signature bytes must match exactly, without interpreting the signature format.</summary>
    [Fact]
    public async Task SignatureMustMatchExactStoredBytes() {
        using var archive = Archive(("S100_ROOT/CATALOG.SIGN", [1, 2, 3]));
        Assert.True(await EncExchangeSetIntegrity.HasSignatureAsync(archive, SHA256.HashData(new byte[] { 1, 2, 3 }), default));
        archive.Position = 0;
        Assert.False(await EncExchangeSetIntegrity.HasSignatureAsync(archive, SHA256.HashData(new byte[] { 4 }), default));
    }

    /// <summary>Missing, empty and duplicate signatures cannot satisfy the detached signature check.</summary>
    [Fact]
    public async Task SignatureRejectsMissingEmptyAndDuplicateEntries() {
        using var missing = Archive(("S100_ROOT/other.sign", [1]));
        using var empty = Archive(("S100_ROOT/CATALOG.SIGN", []));
        using var duplicate = Archive(("S100_ROOT/CATALOG.SIGN", [1]), ("S100_ROOT/catalog.sign", [1]));
        var hash = SHA256.HashData(new byte[] { 1 });
        Assert.False(await EncExchangeSetIntegrity.HasSignatureAsync(missing, hash, default));
        Assert.False(await EncExchangeSetIntegrity.HasSignatureAsync(empty, SHA256.HashData(Array.Empty<byte>()), default));
        Assert.False(await EncExchangeSetIntegrity.HasSignatureAsync(duplicate, hash, default));
    }

    /// <summary>ZIP manifest integrity accepts opaque dataset bytes but rejects an empty or incorrectly named cell.</summary>
    [Fact]
    public void ManifestChecksFileIdentityNotEncodedVersion() {
        using var archive = Archive(("ENC_ROOT/DK5ESBJG.000", [1, 2, 3]));
        Assert.Single(ValidationOutgoingManifest.Read(archive, "S57", "DK5ESBJG", 0));
        using var empty = Archive(("ENC_ROOT/DK5ESBJG.000", []));
        using var wrong = Archive(("ENC_ROOT/DK5ESBJG.001", [1]));
        Assert.Throws<InvalidDataException>(() => ValidationOutgoingManifest.Read(empty, "S57", "DK5ESBJG", 0));
        Assert.Throws<InvalidDataException>(() => ValidationOutgoingManifest.Read(wrong, "S57", "DK5ESBJG", 0));
    }

    /// <summary>Only deterministic rejections and exhausted attempts are terminal.</summary>
    [Theory]
    [InlineData(1, JobFailureCode.CompilerUnavailable, ScheduledJobState.Pending)]
    [InlineData(1, JobFailureCode.ValidatorUnavailable, ScheduledJobState.Pending)]
    [InlineData(1, JobFailureCode.TransferInterrupted, ScheduledJobState.Pending)]
    [InlineData(2, JobFailureCode.RegistrationUnavailable, ScheduledJobState.Pending)]
    [InlineData(2, JobFailureCode.ExecutionTimeout, ScheduledJobState.Pending)]
    [InlineData(3, JobFailureCode.LeaseExpired, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.TransferUncertain, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.VersionConflict, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.InvalidSource, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.ProductionFailed, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.ResultRejected, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.BathymetricInvalidSource, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.BathymetricValidationFailed, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.BathymetricValidatorUnavailable, ScheduledJobState.Pending)]
    [InlineData(3, JobFailureCode.BathymetricArtifactUploadFailed, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.BathymetricCancelled, ScheduledJobState.Cancelled)]
    [InlineData(1, JobFailureCode.ExecutionNotImplemented, ScheduledJobState.Failed)]
    [InlineData(1, JobFailureCode.ExecutionFailed, ScheduledJobState.Pending)]
    [InlineData(3, JobFailureCode.ExecutionFailed, ScheduledJobState.Failed)]
    public void FailurePolicyPreservesTransientRetries(int attempt, JobFailureCode failure, ScheduledJobState expected) =>
        Assert.Equal(expected, RetryPolicy.FailureState(ScheduledJobType.ExportDataset, attempt, 3, failure));

    /// <summary>Builds a small in-memory archive with the specified file identities and bytes.</summary>
    /// <param name="files">Archive entry paths and contents.</param>
    /// <returns>A seekable archive positioned at its beginning.</returns>
    private static MemoryStream Archive(params (string Path, byte[] Bytes)[] files) {
        var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true)) {
            foreach (var file in files) {
                using var entry = zip.CreateEntry(file.Path).Open();
                entry.Write(file.Bytes);
            }
        }
        archive.Position = 0;
        return archive;
    }
}
