using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Operations;

namespace TestProductCatalogueAPI.Unit.Export;

/// <summary>Exercises the shared action matrix independently of the SQL and ArcGIS providers.</summary>
public sealed class ProductActionServiceTests
{
    private static readonly ActionPermissions Full = new(true, true, true);

    [Theory]
    [InlineData(ProductState.Idle, ProductAction.Hold)]
    [InlineData(ProductState.Exported, ProductAction.Hold)]
    [InlineData(ProductState.Frozen)]
    [InlineData(ProductState.ChangesDetected)]
    [InlineData(ProductState.Exporting)]
    [InlineData(ProductState.Validating)]
    [InlineData(ProductState.InTransit)]
    [InlineData(ProductState.AcceptedForDistribution)]
    [InlineData(ProductState.ReadyForDistribution, ProductAction.Hold, ProductAction.Discard, ProductAction.Publish)]
    [InlineData(ProductState.Error, ProductAction.Hold, ProductAction.Discard)]
    [InlineData(ProductState.Rejected, ProductAction.Hold, ProductAction.Discard)]
    [InlineData(ProductState.Published, ProductAction.Hold)]
    [InlineData(ProductState.Cancelled, ProductAction.Hold)]
    public void StandaloneMatrix(ProductState state, params ProductAction[] expected) {
        var track = Track(ProductSpecification.S102, "BATHY", state);
        Assert.Equal(expected, ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, false, Full));
    }

    [Fact]
    public void ExactPairRequiresBothMembersAndSeparatePermissions() {
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = "SOURCE", S57DatasetName = "MAPPED" };
        var source = Track(ProductSpecification.S101, "SOURCE", ProductState.ReadyForDistribution);
        var mapped = Track(ProductSpecification.S57, "MAPPED", ProductState.ReadyForDistribution);
        Assert.Equal(new[] { ProductAction.Pause, ProductAction.Discard, ProductAction.Publish }, ProductActionService.PackageActions(package, source, mapped, Full));
        Assert.Empty(ProductActionService.PackageActions(package, source, mapped, default));
        Assert.Equal(new[] { ProductAction.Publish }, ProductActionService.PackageActions(package, source, mapped, new(false, true, false)));
        Assert.Equal(new[] { ProductAction.Pause, ProductAction.Discard }, ProductActionService.PackageActions(package, source, mapped, new(true, false, false)));
        Assert.Empty(ProductActionService.PackageActions(package, source, null, Full));
        mapped.State = ProductState.ChangesDetected;
        Assert.Empty(ProductActionService.PackageActions(package, source, mapped, Full));
        mapped.State = ProductState.ReadyForDistribution;
        mapped.HasActiveWork = true;
        Assert.Empty(ProductActionService.PackageActions(package, source, mapped, Full));
        mapped.HasActiveWork = false;
        package.IsPaused = true;
        Assert.Equal(new[] { ProductAction.Resume, ProductAction.Discard }, ProductActionService.PackageActions(package, source, mapped, Full));
        mapped.IsManuallyFrozen = true;
        Assert.Empty(ProductActionService.PackageActions(package, source, mapped, Full));
    }

    [Fact]
    public void HeldExecutionCanOnlyBeReleasedAfterItsLeaseExpires() {
        var track = Track(ProductSpecification.S101, "SOURCE", ProductState.Validating);
        track.HasActiveWork = true;
        Assert.Equal(new[] { ProductAction.Hold }, ProductActionService.DatasetActions(ProductSpecification.S101, track, true, false, false, Full));
        track.IsManuallyFrozen = true;
        track.HasLiveExecutionLease = true;
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S101, track, true, false, true, Full));
        track.HasLiveExecutionLease = false;
        Assert.Equal(new[] { ProductAction.Release }, ProductActionService.DatasetActions(ProductSpecification.S101, track, true, false, true, Full));
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S101, track, true, false, true, default));
    }

    [Theory]
    [InlineData(ProductSpecification.S101)]
    [InlineData(ProductSpecification.S57)]
    public void TechnicalValidationIsNotAnOperatorAction(ProductSpecification specification) {
        var track = Track(specification, "SOURCE", ProductState.Exported);
        Assert.DoesNotContain("Validate", Enum.GetNames<ProductAction>());
        Assert.DoesNotContain(ProductAction.Publish, ProductActionService.DatasetActions(specification, track, true, false, false, Full));
        track.HasActiveWork = track.HasBlockingHoldWork = true;
        Assert.Empty(ProductActionService.DatasetActions(specification, track, true, false, false, Full));
    }

    [Fact]
    public void PublicationRequiresEndpointAuthorizationAndLiveKey() {
        var options = new SendToIcEncOptions { Mode = SendToIcEncMode.Live, OperatorKey = "test-only-key" };
        Assert.False(ProductActionService.PublicationAccess(options, null));
        Assert.False(ProductActionService.PublicationAccess(options, "wrong"));
        Assert.True(ProductActionService.PublicationAccess(options, "test-only-key"));
        options.Mode = SendToIcEncMode.Simulation;
        Assert.True(ProductActionService.PublicationAccess(options, null));
        options.Mode = SendToIcEncMode.Disabled;
        Assert.False(ProductActionService.PublicationAccess(options, "test-only-key"));
        var track = Track(ProductSpecification.S102, "BATHY", ProductState.ReadyForDistribution);
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, false, default));
        Assert.Equal(new[] { ProductAction.Publish }, ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, false, new(false, false, true)));
    }

    [Fact]
    public void ActionsSerializeAsNames() {
        var actions = new[] { ProductAction.Publish, ProductAction.Hold, ProductAction.Acknowledge };
        Assert.Equal("[\"Publish\",\"Hold\",\"Acknowledge\"]", JsonSerializer.Serialize(actions));
    }

    private static ProductExportTrackRecord Track(ProductSpecification specification, string name, ProductState state) => new() {
        Id = Guid.NewGuid(), DatasetName = name, ProductSpecification = specification, State = state,
        CandidateEdition = 4, CandidateUpdate = 0, CandidatePreviousState = ProductState.Idle,
        LatestRevisionId = Guid.NewGuid(), HasExchangeSet = true
    };
}
