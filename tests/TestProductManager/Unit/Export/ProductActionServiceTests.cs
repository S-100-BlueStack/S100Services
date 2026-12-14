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
    [InlineData(ProductState.ChangesDetected, ProductAction.Hold)]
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
        Assert.Equal(expected, ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, Full));
    }

    [Fact]
    public void UnverifiedBathymetricCandidateCannotPublish() {
        var track = Track(ProductSpecification.S102, "BATHY", ProductState.ReadyForDistribution);
        track.HasVerifiedBathymetricValidation = false;
        Assert.DoesNotContain(ProductAction.Publish, ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, Full));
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

    /// <summary>Retains accepted and confirmed delivered peers while reserving only the outstanding revision.</summary>
    [Theory]
    [InlineData(true, ProductState.AcceptedForDistribution)]
    [InlineData(false, ProductState.AcceptedForDistribution)]
    [InlineData(true, ProductState.InTransit)]
    [InlineData(false, ProductState.InTransit)]
    public void PartialPublicationSelectsOnlyOutstandingMember(bool retainSource, ProductState retainedState) {
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = "SOURCE", S57DatasetName = "MAPPED" };
        var source = Track(ProductSpecification.S101, "SOURCE", ProductState.ReadyForDistribution);
        var mapped = Track(ProductSpecification.S57, "MAPPED", ProductState.ReadyForDistribution);
        var retained = retainSource ? source : mapped;
        var outstanding = retainSource ? mapped : source;
        retained.State = retainedState;
        retained.HasProtectedDelivery = true;
        retained.HasAcceptedEvidence = retainedState == ProductState.AcceptedForDistribution;
        retained.HasDeliveredEvidence = retainedState == ProductState.InTransit;
        retained.ConfirmedDeliveryMode = SendToIcEncMode.Live;
        Assert.Same(outstanding, Assert.Single(ProductActionService.PublicationMembers(package, source, mapped, SendToIcEncMode.Live)));
        Assert.Contains(ProductAction.Publish, ProductActionService.PackageActions(package, source, mapped, Full));
        Assert.Empty(ProductActionService.PublicationMembers(package, source, mapped, SendToIcEncMode.Simulation));
        outstanding.HasProtectedDelivery = true;
        Assert.Empty(ProductActionService.PublicationMembers(package, source, mapped, SendToIcEncMode.Live));
        outstanding.HasProtectedDelivery = false;
        retained.HasAcceptedEvidence = retained.HasDeliveredEvidence = false;
        Assert.DoesNotContain(ProductAction.Publish, ProductActionService.PackageActions(package, source, mapped, Full));
    }

    /// <summary>Registration is never a distribution operation and requires management permission.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AcceptedPackageRegistrationCandidateRequiresManageAndNoActiveWork(bool paired) {
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = "SOURCE", S57DatasetName = paired ? "MAPPED" : null };
        var source = Track(ProductSpecification.S101, "SOURCE", ProductState.AcceptedForDistribution);
        var mapped = paired ? Track(ProductSpecification.S57, "MAPPED", ProductState.AcceptedForDistribution) : null;
        foreach (var member in mapped is null ? new[] { source } : new[] { source, mapped }) {
            member.HasAcceptedEvidence = true;
            member.HasProtectedDelivery = true;
            member.ConfirmedDeliveryMode = SendToIcEncMode.Live;
        }
        Assert.Equal(new[] { ProductAction.RetryRegistration }, ProductActionService.PackageActions(package, source, mapped, Full));
        Assert.Empty(ProductActionService.PackageActions(package, source, mapped, new(false, true, true)));
        source.HasActiveWork = true;
        Assert.Empty(ProductActionService.PackageActions(package, source, mapped, Full));
    }

    [Theory]
    [InlineData(ProductSpecification.S101)]
    [InlineData(ProductSpecification.S57)]
    public void EncDatasetsNeverAdvertiseIndependentHoldOrRelease(ProductSpecification specification) {
        Assert.Empty(ProductActionService.DatasetActions(specification, null, false, false, Full));
        foreach (var state in Enum.GetValues<ProductState>()) {
            var track = Track(specification, "SOURCE", state);
            foreach (var inPackage in new[] { false, true }) {
                Assert.False(ProductActionService.CanHold(track));
                var actions = ProductActionService.DatasetActions(specification, track, inPackage, false, Full);
                Assert.DoesNotContain(ProductAction.Hold, actions);
                Assert.DoesNotContain(ProductAction.Release, actions);
                if (inPackage) Assert.Empty(actions);
            }
            track.IsManuallyFrozen = true;
            Assert.Empty(ProductActionService.DatasetActions(specification, track, false, false, Full));
        }
    }

    [Fact]
    public void StandaloneBathymetryRetainsHoldAndRelease() {
        var track = Track(ProductSpecification.S102, "BATHY", ProductState.ReadyForDistribution);
        Assert.Contains(ProductAction.Hold, ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, Full));
        track.HasActiveWork = true;
        Assert.False(ProductActionService.CanHold(track));
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, Full));
        track.HasActiveWork = false;
        track.IsManuallyFrozen = true;
        Assert.Equal(new[] { ProductAction.Release }, ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, Full));
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, default));
    }

    [Fact]
    public void FailedMemberAndReadyPeerCanOnlyBeHeldTogether() {
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = "SOURCE", S57DatasetName = "MAPPED" };
        var source = Track(ProductSpecification.S101, "SOURCE", ProductState.Error);
        var mapped = Track(ProductSpecification.S57, "MAPPED", ProductState.ReadyForDistribution);
        Assert.Contains(ProductAction.Pause, ProductActionService.PackageActions(package, source, mapped, Full));
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S101, source, true, false, Full));
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S57, mapped, true, false, Full));
        package.IsPaused = true;
        Assert.Contains(ProductAction.Resume, ProductActionService.PackageActions(package, source, mapped, Full));
        Assert.DoesNotContain(ProductAction.Publish, ProductActionService.PackageActions(package, source, mapped, Full));
    }

    [Fact]
    public void SingleMemberPackageCanBePausedAndResumed() {
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = "SOURCE" };
        var source = Track(ProductSpecification.S101, "SOURCE", ProductState.ReadyForDistribution);
        Assert.Contains(ProductAction.Pause, ProductActionService.PackageActions(package, source, null, Full));
        package.IsPaused = true;
        var actions = ProductActionService.PackageActions(package, source, null, Full);
        Assert.Contains(ProductAction.Resume, actions);
        Assert.DoesNotContain(ProductAction.Publish, actions);
    }

    [Theory]
    [InlineData(ProductSpecification.S101)]
    [InlineData(ProductSpecification.S57)]
    public void TechnicalValidationIsNotAnOperatorAction(ProductSpecification specification) {
        var track = Track(specification, "SOURCE", ProductState.Exported);
        Assert.DoesNotContain("Validate", Enum.GetNames<ProductAction>());
        Assert.DoesNotContain(ProductAction.Publish, ProductActionService.DatasetActions(specification, track, true, false, Full));
        track.HasActiveWork = true;
        Assert.Empty(ProductActionService.DatasetActions(specification, track, true, false, Full));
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
        Assert.Empty(ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, default));
        Assert.Equal(new[] { ProductAction.Publish }, ProductActionService.DatasetActions(ProductSpecification.S102, track, false, false, new(false, false, true)));
    }

    [Fact]
    public void ActionsSerializeAsNames() {
        var actions = new[] { ProductAction.Publish, ProductAction.Hold, ProductAction.Acknowledge };
        Assert.Equal("[\"Publish\",\"Hold\",\"Acknowledge\"]", JsonSerializer.Serialize(actions));
    }

    private static ProductExportTrackRecord Track(ProductSpecification specification, string name, ProductState state) => new() {
        Id = Guid.NewGuid(), DatasetName = name, ProductSpecification = specification, State = state,
        CandidateEdition = 4, CandidateUpdate = 0, CandidatePreviousState = ProductState.Idle,
        LatestRevisionId = Guid.NewGuid(), HasExchangeSet = true, HasVerifiedBathymetricValidation = true
    };
}
