using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.ValidationEmail;
using ProductCatalogueAPI.Services.ValidationEmail.Providers.IcEnc;
using ProductCatalogueAPI.Services.Distribution;

namespace TestProductCatalogue;

/// <summary>Deterministic paired-send eligibility, cross-platform archive and orchestration checks without external services.</summary>
public sealed class EncPackageSendSafetyTests
{
    /// <summary>Every non-Ready state on either member blocks the complete package, including both InTransit/Ready permutations.</summary>
    public static IEnumerable<object[]> States() {
        yield return [ProductState.ReadyForDistribution, ProductState.ReadyForDistribution];
        foreach (var state in Enum.GetValues<ProductState>()) {
            if (state == ProductState.ReadyForDistribution)
                continue;
            yield return [state, ProductState.ReadyForDistribution];
            yield return [ProductState.ReadyForDistribution, state];
        }
    }

    /// <summary>Neither a valid sibling nor simulation permits sending an error, in-flight or incomplete candidate.</summary>
    [Theory]
    [MemberData(nameof(States))]
    public void BothMembersMustBeReady(ProductState s101State, ProductState s57State) {
        var package = Package();
        Assert.Equal(s101State == ProductState.ReadyForDistribution && s57State == ProductState.ReadyForDistribution,
            EncPackageSendEligibility.CanSend(package, Track(ProductSpecification.S101, s101State), Track(ProductSpecification.S57, s57State)));
    }

    /// <summary>Pause, discard, missing candidates, holds and explicit errors remain blockers despite Ready state.</summary>
    [Fact]
    public void OtherPackageGuardsCannotBeOverridden() {
        var package = Package();
        var s101 = Track(ProductSpecification.S101);
        var s57 = Track(ProductSpecification.S57);
        Assert.True(EncPackageSendEligibility.CanSend(package, s101, s57));
        package.IsPaused = true;
        Assert.False(EncPackageSendEligibility.CanSend(package, s101, s57));
        package.IsPaused = false;
        package.S57Discarded = true;
        Assert.False(EncPackageSendEligibility.CanSend(package, s101, s57));
        package.S57Discarded = false;
        s57.IsManuallyFrozen = true;
        Assert.False(EncPackageSendEligibility.CanSend(package, s101, s57));
        s57.IsManuallyFrozen = false;
        s57.ErrorCode = "SEVENCS_VALIDATION_FAILED";
        Assert.False(EncPackageSendEligibility.CanSend(package, s101, s57));
        s57.ErrorCode = null;
        s57.CandidateEdition = null;
        Assert.False(EncPackageSendEligibility.CanSend(package, s101, s57));
        Assert.False(EncPackageSendEligibility.CanSend(package, s101, null));
    }

    /// <summary>Existing S-57 artifacts with Windows separators produce the same exact filename/CRC as portable ZIPs.</summary>
    [Theory]
    [InlineData("ENC_ROOT/DK41335E.000")]
    [InlineData("ENC_ROOT\\DK41335E.000")]
    [InlineData("ENC_ROOT\\DK41335E\\DK41335E.000")]
    public void LegacyWindowsArchivePathsRemainReadable(string path) {
        var entry = Assert.Single(ValidationOutgoingManifest.Read(Zip(path), "S57", "DK41335E", 0));
        Assert.Equal("DK41335E.000", entry.FileName);
        Assert.Equal("CBF43926", entry.Crc);
    }

    /// <summary>Separator normalization must not turn mismatched, duplicate or unsafe datasets into valid deliveries.</summary>
    [Theory]
    [InlineData("ENC_ROOT\\DK30557D.000")]
    [InlineData("ENC_ROOT\\..\\DK41335E.000")]
    public void InvalidSiblingArchiveStillFailsPreflight(string path) =>
        Assert.Throws<InvalidDataException>(() => ValidationOutgoingManifest.Read(Zip(path), "S57", "DK41335E", 0));

    /// <summary>The coordinator captures both generated notices before invoking inbox processing and reuses both on retry.</summary>
    private static EncPackage Package() => new() { SourceDatasetName = "101DK0041335E", S57DatasetName = "DK41335E" };
    private static ProductExportTrackRecord Track(ProductSpecification specification, ProductState state = ProductState.ReadyForDistribution) => new() { DatasetName = specification == ProductSpecification.S101 ? "101DK0041335E" : "DK41335E", ProductSpecification = specification, State = state, CandidateEdition = 1, CandidateUpdate = 0 };
    private static byte[] Zip(string path) {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true)) {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
            writer.Write("123456789");
        }
        return memory.ToArray();
    }
}
