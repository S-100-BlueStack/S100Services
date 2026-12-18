using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;
using static ProductCatalogue.Contracts.LifecycleStatus;
using static ProductCatalogue.Contracts.PackageAction;
using static ProductCatalogue.Contracts.SendToIcEncMode;

namespace TestProductCatalogueAPI;

/// <summary>Portable package policy regressions. No database or native provider is involved.</summary>
public sealed class PackageRulesTests
{
    private static readonly DateTimeOffset Cutoff = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
    private static readonly CatalogueMember Source = new("101DK001", "101DK001", "S-101", 3, 1);
    private static readonly CatalogueMember Peer = new("101DK001", "DK001", "S-57", 7, 0);
    private static readonly CatalogueMember Surface = new("102DK001", "102DK001", "S-102", 0, 0);

    [Fact]
    public void OnlyAuthoritativeCombinationsAreLegal() {
        Assert.Equal(3, Membership.Validate([Source, Peer, Surface]).Length);
        Assert.Single(Membership.Validate([Source]));
        Assert.Single(Membership.Validate([Surface]));
        Assert.Throws<ProductMappingIntegrityException>(() => Membership.Validate([Source, Source]));
        Assert.Throws<ProductMappingIntegrityException>(() => Membership.Validate([Peer]));
        Assert.Throws<ProductMappingIntegrityException>(() => Membership.Validate([Source, Peer, Peer with { DatasetName = "OTHER" }]));
        Assert.Throws<ProductMappingIntegrityException>(() => Membership.Validate([Surface, Peer with { PackageName = Surface.PackageName }]));
        Assert.Throws<ProductMappingIntegrityException>(() => Membership.Validate([Surface with { Update = 1 }]));
        Assert.Throws<ProductMappingIntegrityException>(() => Membership.Validate([Source with { PackageName = "OTHER" }]));
        Assert.Throws<ProductMappingIntegrityException>(() => Membership.Validate([Source, Surface with { PackageName = "101dk001", DatasetName = "101dk001" }]));
    }

    [Theory]
    [InlineData(Idle, Idle, Idle)]
    [InlineData(Idle, ChangesDetected, ChangesDetected)]
    [InlineData(ChangesDetected, Exporting, Exporting)]
    [InlineData(Exporting, Validating, Exporting)]
    [InlineData(ReadyForDistribution, Validating, Validating)]
    [InlineData(ReadyForDistribution, ReadyForDistribution, ReadyForDistribution)]
    [InlineData(ReadyForDistribution, Error, Error)]
    [InlineData(AcceptedForDistribution, InTransit, InTransit)]
    [InlineData(AcceptedForDistribution, AcceptedForDistribution, AcceptedForDistribution)]
    [InlineData(AcceptedForDistribution, ReadyForDistribution, ReadyForDistribution)]
    [InlineData(AcceptedForDistribution, Rejected, Rejected)]
    [InlineData(AcceptedForDistribution, Idle, Error)]
    [InlineData(Rejected, Error, Rejected)]
    public void AggregateIsOrderIndependent(LifecycleStatus a, LifecycleStatus b, LifecycleStatus expected) {
        Assert.Equal(expected, PackageSnapshot.Aggregate([a, b], []));
        Assert.Equal(expected, PackageSnapshot.Aggregate([b, a], []));
    }

    [Fact]
    public void EveryPairHasDeterministicProgressAndActiveJobsPreventIdle() {
        foreach (var a in Enum.GetValues<LifecycleStatus>()) {
            Assert.Equal(a, PackageSnapshot.Aggregate([a], []));
            foreach (var b in Enum.GetValues<LifecycleStatus>()) {
                var status = PackageSnapshot.Aggregate([a, b], []);
                Assert.Equal(status, PackageSnapshot.Aggregate([b, a], []));
                Assert.Equal(a == Idle && b == Idle, status == Idle);
            }
        }
        Assert.Equal(Cataloguing, PackageSnapshot.Aggregate([AcceptedForDistribution], [new(default, default, ScheduledJobType.CatalogueDataset)]));
        Assert.Equal(Exporting, PackageSnapshot.Aggregate([Idle], [new(default, default, ScheduledJobType.ExportDataset)]));
    }

    /// <summary>Membership synchronization must admit a new package before it has any members.</summary>
    [Fact]
    public void NewPackageIsNotBusyBeforeItsPrimaryIsAdded() {
        var p = new PackageSnapshot { PackageId = Guid.NewGuid(), PackageName = Source.PackageName };
        Assert.Empty(p.Products);
        Assert.False(Membership.Busy(p));
    }

    /// <summary>Pending bathymetric work remains protected after removing the dependency on a populated primary product.</summary>
    [Fact]
    public void BathymetricPendingAndFailedWorkPreventsMembershipChanges() {
        var p = Create(Surface);
        Assert.False(Membership.Busy(p));
        p.Pending = Cutoff;
        Assert.True(Membership.Busy(p));
        p.Pending = null;
        p.ExportFailed = true;
        Assert.True(Membership.Busy(p));
    }

    [Fact]
    public void HoldPreservesObservationWithoutInventingACandidate() {
        var p = Create(Source, Peer);
        Assert.Equal(Idle, p.Project(Live).Status);
        Assert.False(Membership.Busy(p));
        p.Pending = Cutoff;
        Assert.False(Membership.Busy(p));
        var view = p.Project(Live);
        Assert.All(view.Products, x => { Assert.Null(x.CurrentCandidate); Assert.Equal(ChangesDetected, x.Status); });
        Assert.Equal([Hold], view.AvailableActions);
        p.Held = true;
        Assert.Equal([Release], p.Project(Live).AvailableActions);
        Assert.Equal(ChangesDetected, p.Project(Live).Status);
        Assert.False(p.CanScanEnc);
    }

    /// <summary>Automatic surface admission must not depend on the presence of a GUI export action.</summary>
    [Fact]
    public void SurfaceProductionRequiresDetectedObservation() {
        var p = Create(Surface);
        Assert.False(p.CanAdmitBathymetricObservation);
        p.Pending = Cutoff;
        Assert.True(p.CanAdmitBathymetricObservation);
        Assert.Equal([Hold], p.Project(Live).AvailableActions);
        p.Held = true;
        Assert.False(p.CanAdmitBathymetricObservation);
        p.Held = false;
        p.CatalogueConflict = true;
        Assert.False(p.CanAdmitBathymetricObservation);
        p.CatalogueConflict = false;
        Set(p.Primary, Error);
        Assert.False(p.CanAdmitBathymetricObservation);
        p.Pending = Cutoff.AddMinutes(1);
        Assert.True(p.CanAdmitBathymetricObservation);
    }

    /// <summary>A compiler failure leaves the pair eligible for detection, not for manual export or publication.</summary>
    [Fact]
    public void MixedCompilerFailureRemainsScanEligibleWithoutExportAction() {
        var p = Create(Source, Peer);
        Set(p.Primary, Error);
        p.Primary.ExchangeId = null;
        Set(p.Products[1], ReadyForDistribution);
        Assert.True(p.CanScanEnc);
        Assert.Equal(Error, p.Project(Live).Status);
        Assert.Equal([Hold, Discard], p.Project(Live).AvailableActions);
        p.Pending = Cutoff.AddMinutes(1);
        Assert.Equal([Hold, Discard], p.Project(Live).AvailableActions);
        Assert.DoesNotContain("Export", Enum.GetNames<PackageAction>());
    }

    [Fact]
    public void CurrentProfileAndActiveJobsDetermineAvailableCommands() {
        var p = Create(Source, Peer);
        foreach (var member in p.Products) Set(member, ReadyForDistribution);
        var first = p.Project(Live);
        Assert.Contains(Publish, first.AvailableActions);
        Assert.DoesNotContain(Publish, p.Project(Disabled).AvailableActions);
        Assert.Equal("Simulation", p.Project(Simulation).DistributionMode);
        Set(p.Primary, ReadyForDistribution);
        Assert.Equal(first.Products[0].CurrentCandidate!.Edition, p.Primary.Current!.Edition);
        Assert.Contains(Publish, p.Project(Live).AvailableActions);
        p.Jobs.Add(new(p.PackageId, Guid.NewGuid(), ScheduledJobType.PublishDataset));
        Assert.Empty(p.Project(Live).AvailableActions);
    }

    /// <summary>A mixed decision is terminal for the entire pair, never a request to replace one member.</summary>
    [Fact]
    public void MixedRejectionClosesOnlyAfterEveryDecision() {
        var p = Create(Source, Peer);
        Set(p.Primary, InTransit, DeliveryState.Delivered);
        var peer = p.Products[1];
        Set(peer, Rejected, DeliveryState.Delivered, DeliveryDecision.Rejected);
        Assert.Equal(InTransit, p.Project(Live).Status);
        Assert.False(p.CanCloseRejection);
        Assert.Equal([Acknowledge], p.Actions(Live).ToArray());
        Set(p.Primary, AcceptedForDistribution, DeliveryState.Delivered, DeliveryDecision.Accepted);
        Assert.True(p.CanCloseRejection);
        Assert.Equal(Rejected, p.Project(Live).Status);
        Assert.Equal([Acknowledge], p.Actions(Live).ToArray());
        Assert.False(p.CanScanEnc);
        foreach (var member in p.Products) {
            member.LastDistributorEdition = member.Current!.Edition;
            member.Current = null;
            member.CurrentCandidateId = null;
        }
        p.SourceThroughUtc = Cutoff;
        Assert.Equal(Idle, p.Project(Live).Status);
        Assert.DoesNotContain("Export", p.Actions(Live).Select(a => a.ToString()));
        Assert.Equal(5, p.Primary.NextEdition);
        Assert.Equal(9, peer.NextEdition);
        Assert.Equal(3, p.Primary.PublishedEdition);
        Assert.Equal(7, peer.PublishedEdition);
        Assert.True(p.CanScanEnc);
    }

    /// <summary>Missing mappings must be discoverable without allowing incomplete ENC production.</summary>
    [Fact]
    public void IncompleteEncCannotExportPublishOrRegister() {
        var p = Create(Source);
        p.Pending = Cutoff;
        Assert.False(p.CompleteMembership);
        Assert.False(p.CanScanEnc);
        Assert.DoesNotContain("Export", p.Actions(Live).Select(a => a.ToString()));
        Set(p.Primary, ReadyForDistribution);
        Assert.DoesNotContain(Publish, p.Actions(Live));
        Set(p.Primary, AcceptedForDistribution, DeliveryState.Delivered, DeliveryDecision.Accepted);
        Assert.DoesNotContain(CatalogueDataset, p.Actions(Live));
    }

    /// <summary>Two ready products from different source snapshots cannot be distributed as a pair.</summary>
    [Fact]
    public void MismatchedSourceSnapshotsAreNotDistributable() {
        var p = Create(Source, Peer);
        foreach (var member in p.Products) Set(member, ReadyForDistribution);
        Assert.Contains(Publish, p.Actions(Live));
        p.Products[1].Current = p.Products[1].Current! with { SnapshotId = Guid.NewGuid() };
        Assert.DoesNotContain(Publish, p.Actions(Live));
    }

    /// <summary>Scan admission is locked throughout export, validation, distribution and cataloguing.</summary>
    [Theory]
    [InlineData(ScheduledJobType.ExportDataset)]
    [InlineData(ScheduledJobType.ValidateDataset)]
    [InlineData(ScheduledJobType.PublishDataset)]
    [InlineData(ScheduledJobType.CatalogueDataset)]
    public void ActiveJobCannotConsumeArchiveWindow(ScheduledJobType job) {
        var p = Create(Source, Peer);
        p.SourceThroughUtc = Cutoff;
        p.Jobs.Add(new(p.PackageId, Guid.NewGuid(), job));
        Assert.False(p.CanScanEnc);
        Assert.NotEqual(Idle, p.Project(Simulation).Status);
        Assert.Equal(Cutoff, p.ScanAfter(Cutoff.AddDays(-1), Simulation));
        Assert.Empty(p.Actions(Simulation));
        p.Jobs.Clear();
        p.Held = true;
        Assert.False(p.CanScanEnc);
        p.Held = false;
        Assert.True(p.CanScanEnc);
    }

    /// <summary>Simulated completion does not rewind ordinary detection, but Live mode replays unpublished history.</summary>
    [Fact]
    public void SimulationReplayDoesNotAdvancePublishedVersionOrRepeatNormalScan() {
        var p = Create(Source, Peer);
        p.SourceThroughUtc = Cutoff;
        p.ScanThroughUtc = Cutoff.AddMinutes(2);
        p.LiveReplayFromUtc = Cutoff.AddHours(-1);
        Assert.Equal(Cutoff.AddMinutes(2), p.ScanAfter(Cutoff.AddDays(-1), Simulation));
        Assert.Equal(Cutoff.AddHours(-1), p.ScanAfter(Cutoff.AddDays(-1), Live));
        Assert.Equal(3, p.Primary.PublishedEdition);
        Set(p.Primary, ReadyForDistribution);
        Set(p.Products[1], ReadyForDistribution);
        Assert.Equal(Cutoff.AddMinutes(2), p.ScanAfter(Cutoff.AddDays(-1), Live));
    }

    [Theory]
    [InlineData(DeliveryState.Reserved)]
    [InlineData(DeliveryState.Uncertain)]
    public void UncertainTransferCannotBeRequeuedOrDiscarded(DeliveryState state) {
        var p = Create(Surface);
        Set(p.Primary, InTransit, state);
        p.Pending = Cutoff.AddDays(1);
        Assert.Equal(InTransit, p.Project(Live).Status);
        Assert.Empty(p.Project(Live).AvailableActions);
    }

    [Fact]
    public void ExportedOrInterruptedValidationCanUseTheExchange() {
        var p = Create(Source, Peer);
        Set(p.Primary, Error);
        Set(p.Products[1], ReadyForDistribution);
        Assert.True(p.CanScanEnc);
        Assert.Equal([Hold, Discard, Validate], p.Project(Live).AvailableActions);
        Assert.Contains(Validate, p.Project(Live).AvailableActions);
        p.Primary.Current = p.Primary.Current! with { Status = Exported };
        Assert.Contains(Validate, p.Project(Live).AvailableActions);
        p.Jobs.Add(new(p.PackageId, Guid.NewGuid(), ScheduledJobType.ValidateDataset));
        Assert.DoesNotContain(Validate, p.Project(Live).AvailableActions);
        p.Jobs.Clear();
        p.Primary.Current = p.Primary.Current! with { ValidationPassed = false };
        Assert.DoesNotContain(Validate, p.Project(Live).AvailableActions);
        Set(p.Products[1], Error);
        Assert.False(p.Products[1].CanValidate);
    }

    [Fact]
    public void PublicationIsNeverAutomaticallyRetriedAndRecoveryIsBounded() {
        foreach (var type in new[] { ScheduledJobType.PublishDataset, ScheduledJobType.PublishBathymetricSurface })
            Assert.Equal(ScheduledJobState.Failed, RetryPolicy.FailureState(type, 1, 3, JobFailureCode.LeaseExpired));
        Assert.Equal(ScheduledJobState.Pending, RetryPolicy.FailureState(ScheduledJobType.CatalogueDataset, 1, 3, JobFailureCode.LeaseExpired));
        Assert.Equal(ScheduledJobState.Failed, RetryPolicy.FailureState(ScheduledJobType.CatalogueDataset, 3, 3, JobFailureCode.LeaseExpired));
    }

    [Fact]
    public void ContractUsesOneStringLifecycleAndExactProducerReservation() {
        var p = Create(Surface);
        Set(p.Primary, ReadyForDistribution);
        var json = JsonSerializer.SerializeToElement(p.Project(Simulation), JsonSerializerOptions.Web);
        Assert.Equal("ReadyForDistribution", json.GetProperty("status").GetString());
        Assert.False(json.TryGetProperty("actionSnapshot", out _));
        var candidate = json.GetProperty("products")[0].GetProperty("currentCandidate").GetProperty("candidateId").GetGuid();
        var plan = new JobLeaseStatus(TimeSpan.FromMinutes(2)) { BathymetricExport = new(candidate, Surface.DatasetName, 0, 1, Cutoff) };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(plan, JsonSerializerOptions.Web);
        Assert.Equal(plan, JsonSerializer.Deserialize<JobLeaseStatus>(bytes, JsonSerializerOptions.Web));
    }

    /// <summary>A malformed provider notice cannot silently approve the current candidate.</summary>
    [Fact]
    public void LiveDecisionRequiresExplicitVersionAndNamedApproval() {
        var notice = new DeliveryNotice(Guid.NewGuid(), 2, 0, DeliveryDecision.Accepted, "provider-123", null);
        var options = JsonSerializerOptions.Web;
        var json = JsonSerializer.SerializeToNode(notice, options)!.AsObject();
        Assert.Equal(notice, json.Deserialize<DeliveryNotice>(options));
        foreach (var key in new[] { "deliveryId", "edition", "update", "decision", "noticeReference" }) {
            var partial = json.DeepClone().AsObject();
            Assert.True(partial.Remove(key));
            Assert.Throws<JsonException>(() => partial.Deserialize<DeliveryNotice>(options));
        }
        json["decision"] = 0;
        Assert.Throws<JsonException>(() => json.Deserialize<DeliveryNotice>(options));
    }

    /// <summary>A version that cannot be incremented must not break an entire detector receipt.</summary>
    [Fact]
    public void ExhaustedEditionBlocksExportWithoutWrapping() {
        var p = Create(Source with { Edition = int.MaxValue }, Peer);
        p.Pending = Cutoff;
        Assert.False(p.Primary.CanReserveEdition);
        Assert.Throws<WorkflowConflict>(() => p.Primary.NextEdition);
    }

    private static PackageSnapshot Create(params CatalogueMember[] members) {
        var p = new PackageSnapshot { PackageId = Guid.NewGuid(), PackageName = members[0].PackageName };
        foreach (var m in members) p.Products.Add(new() {
            PackageId = p.PackageId,
            ProductId = Guid.NewGuid(),
            DatasetName = m.DatasetName,
            PublishedEdition = m.Edition,
            PublishedUpdate = m.Update,
            ProductSpecification = m.Specification
        });
        return p;
    }

    private static void Set(ProductSnapshot x, LifecycleStatus status, DeliveryState? state = null, DeliveryDecision? decision = null) {
        var id = Guid.NewGuid();
        x.CurrentCandidateId = id;
        x.ExchangeId = Guid.NewGuid();
        x.Current = new(id, x.ProductId, x.PackageId, x.Spec == "S102" ? null : x.PackageId, x.PublishedEdition, x.PublishedUpdate, x.NextEdition, 0, Cutoff, status, null, null,
            state == null ? [] : [new(Guid.NewGuid(), id, Guid.NewGuid(), "Live", state.Value, decision, Cutoff, null, null, null, null, null)]);
    }
}