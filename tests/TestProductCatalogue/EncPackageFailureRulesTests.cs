using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Operations;

namespace TestProductCatalogue;

/// <summary>Checks failed-pair retirement and edition allocation without any external stores or clocks.</summary>
public sealed class EncPackageFailureRulesTests
{
    /// <summary>An IC-ENC rejection permits retiring a safe sibling, including one accepted or in transit.</summary>
    [Theory]
    [InlineData(ProductState.InTransit, ProductState.Rejected)]
    [InlineData(ProductState.AcceptedForDistribution, ProductState.Rejected)]
    [InlineData(ProductState.Rejected, ProductState.AcceptedForDistribution)]
    [InlineData(ProductState.Rejected, ProductState.ReadyForDistribution)]
    [InlineData(ProductState.Rejected, ProductState.Rejected)]
    [InlineData(ProductState.Rejected, ProductState.Error)]
    public void FailedPairsCanBeAcknowledged(ProductState s101, ProductState s57) =>
        Assert.True(EncPackageFailureRules.CanAcknowledge(Package(), Track(ProductSpecification.S101, s101), Track(ProductSpecification.S57, s57)));

    /// <summary>Normal waiting and publication are protected, as are active encoders and validators.</summary>
    [Theory]
    [InlineData(ProductState.InTransit, ProductState.InTransit)]
    [InlineData(ProductState.AcceptedForDistribution, ProductState.InTransit)]
    [InlineData(ProductState.AcceptedForDistribution, ProductState.AcceptedForDistribution)]
    [InlineData(ProductState.ReadyForDistribution, ProductState.ReadyForDistribution)]
    [InlineData(ProductState.Exporting, ProductState.Error)]
    [InlineData(ProductState.Error, ProductState.Validating)]
    [InlineData(ProductState.Rejected, ProductState.Validating)]
    [InlineData(ProductState.Exporting, ProductState.Rejected)]
    [InlineData(ProductState.Error, ProductState.ReadyForDistribution)]
    [InlineData(ProductState.ReadyForDistribution, ProductState.Error)]
    [InlineData(ProductState.Error, ProductState.Error)]
    [InlineData(ProductState.Error, ProductState.InTransit)]
    public void HealthyOrActivePairsCannotBeAcknowledged(ProductState s101, ProductState s57) =>
        Assert.False(EncPackageFailureRules.CanAcknowledge(Package(), Track(ProductSpecification.S101, s101), Track(ProductSpecification.S57, s57)));

    /// <summary>Diagnostic text cannot substitute for an IC-ENC rejection, even if it contains rejection wording.</summary>
    /// <param name="message">Package and candidate diagnostic that must not grant retirement.</param>
    [Theory]
    [InlineData("SevenCs found one critical finding.")]
    [InlineData("RejectedByIC-ENC")]
    public void ErrorsWithoutARejectedCandidateCannotBeAcknowledged(string message) {
        var package = Package();
        package.ErrorMessage = message;
        var s101 = Track(ProductSpecification.S101, ProductState.Error);
        s101.ErrorCode = "SEVENCS_VALIDATION_FAILED";
        s101.ErrorMessage = message;
        var s57 = Track(ProductSpecification.S57, ProductState.ReadyForDistribution);
        Assert.False(EncPackageFailureRules.CanAcknowledge(package, s101, s57));
    }

    /// <summary>Independent manual holds, mismatched identities and missing tracks never authorize a reset.</summary>
    [Fact]
    public void ExactPairAndManualHoldGuardsRemainRequired() {
        var s101 = Track(ProductSpecification.S101, ProductState.Rejected);
        var s57 = Track(ProductSpecification.S57, ProductState.InTransit);
        s57.IsManuallyFrozen = true;
        Assert.False(EncPackageFailureRules.CanAcknowledge(Package(), s101, s57));
        s57.IsManuallyFrozen = false;
        s57.DatasetName = "OTHER";
        Assert.False(EncPackageFailureRules.CanAcknowledge(Package(), s101, s57));
        Assert.False(EncPackageFailureRules.CanAcknowledge(Package(), s101, null));
    }

    /// <summary>A second rejection can close an already acknowledged pair, but pausing must not strand repair work.</summary>
    [Fact]
    public void PendingRetiredPeerDoesNotPreventAcknowledgingSecondRejection() {
        var package = Package();
        var source = Track(ProductSpecification.S101, ProductState.ChangesDetected);
        source.CandidateEdition = source.CandidateUpdate = null;
        source.AcknowledgedEdition = 2;
        var mapped = Track(ProductSpecification.S57, ProductState.Rejected);
        Assert.True(EncPackageFailureRules.CanAcknowledge(package, source, mapped));
        package.IsPaused = true;
        Assert.False(EncPackageFailureRules.CanAcknowledge(package, source, mapped));
    }

    /// <summary>The next edition exceeds an abandoned candidate without promoting it to a published S-128 version.</summary>
    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(1, 2, 3)]
    [InlineData(5, 2, 6)]
    public void AcknowledgedEditionsAreNeverReused(int published, int acknowledged, int expected) {
        var track = new ProductExportTrackRecord { PublishedEdition = published, AcknowledgedEdition = acknowledged };
        Assert.Equal(expected, track.NextNewEdition);
        Assert.Equal(published, track.PublishedEdition);
    }

    /// <summary>Sources with no retired failures retain the existing edition allocation rule.</summary>
    [Fact]
    public void UnacknowledgedSourcesRetainTheirExistingEditionRule() => Assert.Equal(1, new ProductExportTrackRecord().NextNewEdition);

    /// <summary>Builds an exact shared snapshot identity.</summary>
    private static EncPackage Package() => new() { Id = Guid.NewGuid(), SourceDatasetName = "101DK0041335E", S57DatasetName = "DK41335E" };

    /// <summary>Creates one member with the canonical package identity.</summary>
    private static ProductExportTrackRecord Track(ProductSpecification specification, ProductState state) => new() {
        DatasetName = specification == ProductSpecification.S101 ? "101DK0041335E" : "DK41335E",
        ProductSpecification = specification, State = state, CandidateEdition = 2, CandidateUpdate = 0
    };
}
