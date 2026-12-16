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

    [Fact]
    public void HoldPreservesObservationWithoutInventingACandidate() {
        var p = Create(Source, Peer);
        Assert.Equal(Idle, p.Project(Live).Status);
        Assert.False(Membership.Busy(p));
        p.Pending = Cutoff;
        Assert.True(Membership.Busy(p));
        var view = p.Project(Live);
        Assert.All(view.Products, x => { Assert.Null(x.CurrentCandidate); Assert.Equal(ChangesDetected, x.Status); });
        Assert.Contains(Export, view.AvailableActions);
        p.Held = true;
        Assert.Equal([Release], p.Project(Live).AvailableActions);
        Assert.Equal(ChangesDetected, p.Project(Live).Status);
        Assert.DoesNotContain(Export, p.Project(Live).AvailableActions);
    }

    [Fact]
    public void InitialSurfaceRequiresCommittedBaseline() {
        var p = Create(Surface);
        Assert.DoesNotContain(Export, p.Project(Live).AvailableActions);
        p.Baseline = Cutoff;
        Assert.Contains(Export, p.Project(Live).AvailableActions);
        p.CatalogueConflict = true;
        Assert.DoesNotContain(Export, p.Project(Live).AvailableActions);
    }

    [Fact]
    public void CurrentProfileAndActiveJobsDetermineAvailableCommands() {
        var p = Create(Source);
        Set(p.Primary, ReadyForDistribution);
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

    [Fact]
    public void RejectedPeerRepairProtectsAcceptedMemberAndItsVersion() {
        var p = Create(Source, Peer);
        Set(p.Primary, AcceptedForDistribution, DeliveryState.Delivered, DeliveryDecision.Accepted);
        var peer = p.Products[1];
        Set(peer, Rejected, DeliveryState.Delivered, DeliveryDecision.Rejected);
        Assert.Equal([Acknowledge], p.Project(Live).AvailableActions);
        peer.Repair = true;
        peer.Current = null;
        peer.LastRejected = 8;
        Assert.Equal(9, peer.NextEdition);
        Assert.Equal([Export], p.Project(Live).AvailableActions);
        Assert.Equal(peer, Assert.Single(p.Targets));
        peer.Repair = false;
        Set(peer, ReadyForDistribution);
        Assert.Equal([Publish], p.Project(Live).AvailableActions);
        Assert.Empty(p.Project(Simulation).AvailableActions);
        Set(peer, AcceptedForDistribution, DeliveryState.Delivered, DeliveryDecision.Accepted);
        Assert.Equal([CatalogueDataset], p.Project(Disabled).AvailableActions);
        Assert.True(Membership.Matches(p, [Source, Peer]));
        Assert.False(Membership.Matches(p, [Source]));
        Assert.True(Membership.Matches(p, [Source with { Edition = 4, Update = 0 }, Peer with { Edition = 9 }], true));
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
        Assert.Equal(p.Primary, Assert.Single(p.Targets));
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
        var p = Create(Source with { Edition = int.MaxValue });
        p.Pending = Cutoff;
        Assert.DoesNotContain(Export, p.Project(Live).AvailableActions);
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
        x.Current = new(id, x.ProductId, x.PackageId, null, x.PublishedEdition, x.PublishedUpdate, x.NextEdition, 0, Cutoff, status, null, null,
            state == null ? [] : [new(Guid.NewGuid(), id, Guid.NewGuid(), "Live", state.Value, decision, Cutoff, null, null, null, null, null)]);
    }
}