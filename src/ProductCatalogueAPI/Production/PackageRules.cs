using System.Security.Cryptography;
using System.Text.Json;
using ProductCatalogue.Contracts;
using static ProductCatalogue.Contracts.LifecycleStatus;
using static ProductCatalogue.Contracts.PackageAction;
using static ProductCatalogue.Contracts.ScheduledJobType;

namespace ProductCatalogueAPI.Production;

/// <summary>A conditional write lost its precondition. Roll back the entire operation.</summary>
internal sealed class WorkflowConflict : Exception
{
    internal static void Require(bool condition) {
        if (!condition) throw new WorkflowConflict();
    }
}

/// <summary>One read of all facts used to project a package or admit a command.</summary>
internal sealed class PackageRow
{
    public Guid PackageId { get; set; }
    public string PackageName { get; set; } = "";
    public byte[] VersionStamp { get; set; } = [];
    public bool Held { get; set; }
    public bool CatalogueConflict { get; set; }
    public bool ExportFailed { get; set; }
    public DateTimeOffset? ReplayFromUtc { get; set; }
    public DateTimeOffset? Pending { get; set; }
    public DateTimeOffset? Baseline { get; set; }
    public List<ProductRow> Products { get; } = [];
    public List<ActiveJob> Jobs { get; } = [];
    internal ProductRow Primary => Products.Single(x => x.DatasetName == PackageName);
    internal bool Bathymetric => Primary.ProductSpecification == "S-102";
    internal bool NeedsRepair => Products.Any(x => x.Repair || x.Current?.Status == Error);
    internal bool Protected => Products.Any(x => x.Protected);
    internal bool Accepted => Products.All(x => x.Accepted) && Products.Select(x => x.Transfer?.Mode).Distinct().Count() == 1;
    internal bool Initial => Bathymetric && Baseline.HasValue && Primary.PublishedEdition == 0 && Primary.Current is null;
    internal IEnumerable<ProductRow> Targets => Products.Where(x => !x.Protected && (!NeedsRepair || x.Repair || x.Current?.Status == Error));

    /// <summary>Exact current identities, including missing members, fence asynchronous package work.</summary>
    internal Guid?[] Identities => Products.Select(p => p.Current?.CandidateId).ToArray();

    /// <summary>One eligibility computation serves both the public projection and locked mutation.</summary>
    internal Package Project(SendToIcEncMode mode) {
        var products = Products.Select(p => new Product(p.ProductId, p.DatasetName, p.ProductSpecification, p.PublishedEdition,
            p.PublishedUpdate, StatusOf(p), p.Current)).ToArray();
        var actions = Actions(mode).ToArray();
        var token = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            PackageId,
            VersionStamp,
            Held,
            CatalogueConflict,
            ExportFailed,
            Pending,
            Initial,
            mode,
            products,
            Jobs,
            actions
        })));
        return new(PackageId, PackageName, Aggregate(products.Select(x => x.Status), Jobs, CatalogueConflict || ExportFailed),
            Held, CatalogueConflict, Pending.HasValue, mode.ToString(), token, actions, products);
    }

    /// <summary>Transfers take priority over new observations. Recovery cannot be inferred solely from package status.</summary>
    internal LifecycleStatus StatusOf(ProductRow p) {
        if (p.Transfer is { } transfer)
            return transfer.Decision switch {
                DeliveryDecision.Accepted => Jobs.Any(j => j.JobType == ScheduledJobType.CatalogueDataset) ? Cataloguing : AcceptedForDistribution,
                DeliveryDecision.Rejected => Rejected,
                _ => InTransit
            };
        if (p.Repair || Pending.HasValue && !NeedsRepair && !Protected && !Products.Any(x => x.Repaired) && p.Current?.Status is null or ReadyForDistribution)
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
    private IEnumerable<PackageAction> Actions(SendToIcEncMode mode) {
        if (Jobs.Count != 0) yield break;
        if (Held) { yield return Release; yield break; }
        if (Products.Any(x => x.Transfer?.State == DeliveryState.Delivered && x.Transfer.Decision is null || x.Current?.Status == Rejected))
            yield return Acknowledge;
        if (Products.Any(x => x.Transfer is { Decision: null })) yield break;
        if (Accepted) { yield return PackageAction.CatalogueDataset; yield break; }
        if (!Protected) {
            if (!CatalogueConflict) yield return Hold;
            if (Products.Any(x => x.Current != null || x.Repair) || ExportFailed) yield return Discard;
        }
        if (CatalogueConflict || Products.Any(x => x.Current?.Status == Rejected)) yield break;
        if (Products.Any(p => p.RetryValidation)) yield return Validate;
        if ((Pending.HasValue && !Products.Any(x => x.Repaired) || NeedsRepair || Initial || ExportFailed) && Targets.Any() &&
            Targets.All(p => p.CanReserveEdition) && Primary.CanReserveEdition && (!Protected || NeedsRepair))
            yield return Export;
        if (mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation &&
            Products.All(p => p.Accepted ? p.Transfer!.Mode == mode.ToString() : p.Current?.Status == ReadyForDistribution && p.ExchangeId.HasValue)
            && (!Pending.HasValue || Protected || Products.Any(p => p.Repaired)) && !ExportFailed)
            yield return Publish;
    }
}

/// <summary>Durable membership with at most one exact current attempt.</summary>
internal sealed class ProductRow
{
    public Guid ProductId { get; set; }
    public Guid PackageId { get; set; }
    public string DatasetName { get; set; } = "";
    public string ProductSpecification { get; set; } = "";
    public int PublishedEdition { get; set; }
    public int PublishedUpdate { get; set; }
    public int LastRejected { get; set; }
    public Guid? CurrentCandidateId { get; set; }
    public Guid? ExchangeId { get; set; }
    public bool Repair { get; set; }
    public bool Repaired { get; set; }
    public Candidate? Current { get; set; }
    internal bool CanReserveEdition => Math.Max(LastRejected, PublishedEdition) < int.MaxValue;
    internal int NextEdition => CanReserveEdition ? Math.Max(LastRejected, PublishedEdition) + 1 : throw new WorkflowConflict();
    internal string Spec => ProductSpecification.Replace("-", "");
    internal CandidateDelivery? Transfer => Current?.Deliveries.SingleOrDefault(x => x.State != DeliveryState.Absent);
    internal bool Protected => Transfer != null;
    internal bool Accepted => Current?.Status == AcceptedForDistribution && Transfer?.Decision == DeliveryDecision.Accepted;
    internal bool RetryValidation => ProductSpecification == "S-101" && Current is { Status: Error, ValidationPassed: null } && ExchangeId.HasValue;
}

/// <summary>Package reads do not expose lease secrets or payloads.</summary>
internal sealed record ActiveJob(Guid PackageId, Guid JobId, ScheduledJobType JobType);