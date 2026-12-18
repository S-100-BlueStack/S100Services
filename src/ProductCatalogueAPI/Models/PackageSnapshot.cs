using ProductCatalogue.Contracts;
using static ProductCatalogue.Contracts.LifecycleStatus;
using static ProductCatalogue.Contracts.PackageAction;
using static ProductCatalogue.Contracts.ScheduledJobType;

namespace ProductCatalogueAPI.Models;

/// <summary>One read of all facts used to project a package or admit a command.</summary>
internal sealed class PackageSnapshot
{
    public Guid PackageId { get; set; }
    public string PackageName { get; set; } = "";
    public bool Held { get; set; }
    public bool CatalogueConflict { get; set; }
    public bool ExportFailed { get; set; }
    /// <summary>Source observation cutoff of the last admitted ENC snapshot, never the completion time.</summary>
    public DateTimeOffset? SourceThroughUtc { get; set; }
    /// <summary>Last eligible scan inspected, including scans that produced no relevant work.</summary>
    public DateTimeOffset? ScanThroughUtc { get; set; }
    /// <summary>Earliest source boundary of simulated production not yet processed in Live mode.</summary>
    public DateTimeOffset? LiveReplayFromUtc { get; set; }
    public DateTimeOffset? ReplayFromUtc { get; set; }
    public DateTimeOffset? Pending { get; set; }
    public List<ProductSnapshot> Products { get; } = [];
    public List<ActiveJob> Jobs { get; } = [];
    internal ProductSnapshot Primary => Products.Single(x => x.DatasetName == PackageName);
    internal bool Bathymetric => Primary.ProductSpecification == "S-102";
    /// <summary>Incomplete ENC mappings remain visible but may not enter production.</summary>
    internal bool CompleteMembership => Bathymetric || Products.Count == 2 && Products.Count(x => x.Spec == "S57") == 1;
    internal bool UnresolvedDelivery => Products.Any(x => x.Transfer is { Decision: null });
    internal bool CanCloseRejection => Jobs.Count == 0 && !UnresolvedDelivery &&
        Products.Any(x => x.Transfer?.Decision == DeliveryDecision.Rejected);
    /// <summary>Only terminal, unprotected work may be replaced by a newer ENC observation.</summary>
    internal bool CanScanEnc => !Bathymetric && CompleteMembership && !Held && !CatalogueConflict &&
        Jobs.Count == 0 && !Protected && Products.All(x => x.Current?.Status is null or ReadyForDistribution or Error);
    /// <summary>Replay simulation only while no exact current candidate can be published or recovered.</summary>
    internal bool ReplayingSimulation(SendToIcEncMode mode) =>
        mode == SendToIcEncMode.Live && LiveReplayFromUtc.HasValue && Products.All(x => x.Current == null);
    /// <summary>Choose the exclusive source window; never use the time of job completion.</summary>
    internal DateTimeOffset ScanAfter(DateTimeOffset initial, SendToIcEncMode mode) =>
        ReplayingSimulation(mode) ? LiveReplayFromUtc!.Value : ScanThroughUtc ?? SourceThroughUtc ?? initial;
    /// <summary>A distributable ENC pair must originate from one admitted source snapshot and cutoff.</summary>
    internal bool ConsistentCandidates => Bathymetric || CompleteMembership && Primary.Current is { SnapshotId: not null } primary &&
        Products.All(x => x.Current is { } current && current.SnapshotId == primary.SnapshotId && current.SourceThroughUtc == primary.SourceThroughUtc);
    internal bool Protected => Products.Any(x => x.Protected);
    internal bool Accepted => ConsistentCandidates && Products.All(x => x.Accepted) && Products.Select(x => x.Transfer?.Mode).Distinct().Count() == 1;
    /// <summary>Admit a surface observation independently of operator commands; do not retry an unchanged failed candidate.</summary>
    internal bool CanAdmitBathymetricObservation => Bathymetric && Pending is { } pending && !Held && !CatalogueConflict &&
        !ExportFailed && Jobs.Count == 0 && !Protected && Products.All(p => p.CanReserveEdition &&
            p.Current?.Status != Rejected && !(p.Current is { Status: Error } current && current.SourceThroughUtc >= pending));

    /// <summary>Exact current identities, including missing members, fence asynchronous package work.</summary>
    internal Guid?[] Identities => Products.Select(p => p.Current?.CandidateId).ToArray();

    /// <summary>One eligibility computation serves both the public projection and locked mutation.</summary>
    internal Package Project(SendToIcEncMode mode) {
        var products = Products.Select(p => new Product(p.ProductId, p.DatasetName, p.ProductSpecification, p.PublishedEdition,
            p.PublishedUpdate, StatusOf(p), p.Current)).ToArray();
        var actions = Actions(mode).ToArray();
        return new(PackageId, PackageName, Aggregate(products.Select(x => x.Status), Jobs, ExportFailed || CatalogueConflict && Products.Any(x => x.Current != null)),
            Held, CatalogueConflict || !CompleteMembership, Pending.HasValue, mode.ToString(), actions, products);
    }

    /// <summary>Transfers take priority over new observations. Recovery cannot be inferred solely from package status.</summary>
    internal LifecycleStatus StatusOf(ProductSnapshot p) {
        if (p.Transfer is { } transfer)
            return transfer.Decision switch {
                DeliveryDecision.Accepted => Jobs.Any(j => j.JobType == ScheduledJobType.CatalogueDataset) ? Cataloguing : AcceptedForDistribution,
                DeliveryDecision.Rejected => Rejected,
                _ => InTransit
            };
        if (Pending.HasValue && !Protected && p.Current?.Status is null or ReadyForDistribution)
            return ChangesDetected;
        return p.Current?.Status ?? Idle;
    }

    /// <summary>Active work wins over historical errors. Only unanimous acceptance permits registration.</summary>
    internal static LifecycleStatus Aggregate(IEnumerable<LifecycleStatus> states, IReadOnlyList<ActiveJob> jobs, bool fault = false) {
        var set = states.ToHashSet();
        if (jobs.Any(j => j.JobType == ScheduledJobType.CatalogueDataset) || set.Contains(Cataloguing)) return Cataloguing;
        if (jobs.Any(j => j.JobType is ExportDataset or ExportBathymetricSurface) || set.Contains(Exporting)) return Exporting;
        if (jobs.Any(j => j.JobType == ValidateDataset) || set.Contains(Validating)) return Validating;
        if (jobs.Any(j => j.JobType is PublishDataset or PublishBathymetricSurface) || set.Contains(InTransit)) return InTransit;
        if (set.Contains(Rejected)) return Rejected;
        if (fault || set.Contains(Error) || set.Count == 0) return Error;
        if (set.Contains(Exported)) return Exported;
        if (set.Contains(ChangesDetected)) return ChangesDetected;
        if (set.Count == 1) return set.Single();
        if (set.SetEquals([AcceptedForDistribution, ReadyForDistribution])) return ReadyForDistribution;
        return Error;
    }

    /// <summary>Apply exact member protection before considering any candidate-changing command.</summary>
    internal IEnumerable<PackageAction> Actions(SendToIcEncMode mode) {
        if (Jobs.Count != 0) yield break;
        if (Held) { yield return Release; yield break; }
        if (Products.Any(x => x.Transfer is { State: DeliveryState.Delivered, Decision: null, Mode: "Live" }) || CanCloseRejection)
            yield return Acknowledge;
        if (UnresolvedDelivery || CanCloseRejection) yield break;
        if (Accepted) { yield return PackageAction.CatalogueDataset; yield break; }
        if (!Protected) {
            if (!CatalogueConflict && CompleteMembership) yield return Hold;
            if (Products.Any(x => x.Current != null) || ExportFailed) yield return Discard;
        }
        if (CatalogueConflict || !CompleteMembership || Products.Any(x => x.Current?.Status == Rejected)) yield break;
        if (Products.Any(p => p.CanValidate)) yield return Validate;
        if (ConsistentCandidates && mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation &&
            Products.All(p => p.Accepted ? p.Transfer!.Mode == mode.ToString() : p.Current?.Status == ReadyForDistribution && p.ExchangeId.HasValue)
            && (!Pending.HasValue || Protected) && !ExportFailed)
            yield return Publish;
    }
}

/// <summary>Durable membership with at most one exact current attempt.</summary>
internal sealed class ProductSnapshot
{
    public Guid ProductId { get; set; }
    public Guid PackageId { get; set; }
    public string DatasetName { get; set; } = "";
    public string ProductSpecification { get; set; } = "";
    public int PublishedEdition { get; set; }
    public int PublishedUpdate { get; set; }
    public int LastDistributorEdition { get; set; }
    public Guid? CurrentCandidateId { get; set; }
    public Guid? ExchangeId { get; set; }
    public Candidate? Current { get; set; }
    internal bool CanReserveEdition => Math.Max(LastDistributorEdition, PublishedEdition) < int.MaxValue;
    internal int NextEdition => CanReserveEdition ? Math.Max(LastDistributorEdition, PublishedEdition) + 1 : throw new WorkflowConflict();
    internal string Spec => ProductSpecification.Replace("-", "");
    internal CandidateDelivery? Transfer => Current?.Deliveries.SingleOrDefault(x => x.State != DeliveryState.Absent);
    internal bool Protected => Transfer != null;
    internal bool Accepted => Current?.Status == AcceptedForDistribution && Transfer?.Decision == DeliveryDecision.Accepted;
    internal bool CanValidate => ProductSpecification == "S-101" && Current is { Status: Exported or Error, ValidationPassed: null } && ExchangeId.HasValue;
}

/// <summary>Package reads do not expose lease secrets or payloads.</summary>
internal sealed record ActiveJob(Guid PackageId, Guid JobId, ScheduledJobType JobType);
