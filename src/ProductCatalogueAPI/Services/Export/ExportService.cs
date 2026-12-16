using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Scheduling;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Export;

/// <summary>Owns shared ENC snapshot relevance, exact member reservations and validation admission.</summary>
public sealed class ExportService(JobService jobs)
{
    private static async Task<EncFeatureChange[]> ReadChangesAsync(WorkflowTransaction tx, PackageSnapshot package, DateTimeOffset through) {
        var id = package.PackageId;
        // A replay contains cumulative changes as well as a delta. Only observations newer than
        // the retained snapshot can justify replacing a healthy candidate.
        var lower = package.Products.Min(x => x.Current?.SourceThroughUtc)?.UtcDateTime ?? package.ReplayFromUtc?.UtcDateTime;
        var baseline = (await tx.Observations.Checkpoint(DpcArchiveBaseline.StateKey))?.UtcDateTime;
        if (lower == null || baseline > lower) lower = baseline;
        var rows = await tx.Observations.Changes(id, through);
        return rows.SelectMany(s => s.Changes.Concat(s.SinceSnapshot))
            .Where(c => !lower.HasValue || c.EditedAtUtc > lower)
            .GroupBy(c => c.FeatureId, StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(c => c.EditedAtUtc)!).ToArray();
    }

    internal async Task<Guid> EnqueueAsync(WorkflowTransaction tx, PackageSnapshot package, bool manual) {
        var through = package.Pending ?? (package.Initial && !manual ? package.Baseline : null) ?? await tx.Now();
        await tx.Packages.SetExportFailure(package.PackageId, false);
        if (package.Bathymetric) return await ReserveAsync(tx, package, package.Primary, null, through, manual);
        var changes = await ReadChangesAsync(tx, package, through);
        var plan = new EncSnapshotPlan(package.PackageName, package.Primary.NextEdition, package.Primary.PublishedEdition == 0,
            changes.Where(c => c.CurrentInProduct && !c.Deleted).Select(c => c.FeatureId).ToArray(), through.UtcDateTime) {
            PriorPublishedEdition = package.Primary.PublishedEdition > 0 && package.Primary.Current == null ? package.Primary.PublishedEdition : null,
            PriorMembershipCandidates = changes.Select(c => c.FeatureId).ToArray(),
            PriorExplicitRemovals = changes.Where(c => !c.CurrentInProduct || c.Deleted).Select(c => c.FeatureId).ToArray()
        };
        return await jobs.EnqueueAsync(tx, ExportDataset, new(package.Identities, Snapshot: plan, Repair: package.NeedsRepair, Manual: manual), package.PackageId);
    }

    /// <summary>Reserve only after proving relevance. Irrelevant AOI intersections never replace an existing candidate.</summary>
    internal async Task ApplySnapshotAsync(WorkflowTransaction tx, PackageSnapshot package, Job job, EncSnapshotResult result) {
        var plan = job.Plan.Snapshot!;
        Require(result.Lease == job.Lease && result.IncludedFeatures is { Length: <= 200000 } &&
            result.IncludedFeatures.All(id => Guid.TryParse(id, out _)) && !string.IsNullOrWhiteSpace(result.Yaml) &&
            EncSnapshotMembership.MatchesCell(result.Yaml, package.PackageName));
        var through = new DateTimeOffset(plan.ThroughUtc);
        var changes = await ReadChangesAsync(tx, package, through);
        var included = result.IncludedFeatures.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = changes.Where(c => c.Deleted || !c.CurrentInProduct || !included.Contains(c.FeatureId))
            .Select(c => c.FeatureId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prior = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (removed.Count > 0) {
            foreach (var snapshot in package.Products.Select(x => x.Current?.SnapshotId).OfType<Guid>().Distinct()) {
                var old = await tx.Observations.SourceFor(snapshot);
                prior.UnionWith(EncSnapshotMembership.FindSourceMembers(old.DatasetYaml, removed));
                prior.UnionWith(EncSnapshotMembership.ReadSummaryFeatureIds(old.SummaryYaml));
            }
            if (plan.PriorPublishedEdition.HasValue) {
                Require(result.PriorPublishedMembers != null && result.PriorPublishedMembers.All(removed.Contains));
                prior.UnionWith(result.PriorPublishedMembers!);
            }
        }
        var relevant = changes.Where(c => c.CurrentInProduct && !c.Deleted && included.Contains(c.FeatureId) || prior.Contains(c.FeatureId))
            .SelectMany(c => c.Paths.Select(path => new ProductChange(c.FeatureId, c.Code, path, c.EditedAtUtc, c.Deleted))).ToArray();
        if (!job.Plan.Manual && !job.Plan.Repair && relevant.Length == 0) {
            await tx.Observations.ClearThrough(package.PackageId, through);
            if (package.Products.All(x => x.Current == null))
                await tx.Observations.SetReplay(package.PackageId, null);
            return;
        }
        var id = Guid.NewGuid();
        var summary = EncChangeSummary.SerializeManual(package.PackageName, package.ReplayFromUtc?.UtcDateTime ?? plan.ThroughUtc, plan.ThroughUtc, relevant);
        var peer = package.Products.SingleOrDefault(x => x.Spec == "S57");
        await tx.Observations.SaveSnapshot(id, package.PackageId, through, result.Yaml, summary, package.Primary.ProductId, peer?.ProductId);
        foreach (var product in package.Targets) await ReserveAsync(tx, package, product, id, through, job.Plan.Manual);
        if (!job.Plan.Repair || package.Targets.Count() == package.Products.Count) await tx.Observations.ClearThrough(package.PackageId, through);
    }

    private async Task<Guid> ReserveAsync(WorkflowTransaction tx, PackageSnapshot package, ProductSnapshot product, Guid? snapshot, DateTimeOffset through, bool manual) {
        Require(!product.Protected);
        await tx.Packages.Retire(product, CandidateOutcome.Superseded);
        var candidate = Guid.NewGuid();
        var edition = product.NextEdition;
        await tx.Packages.Reserve(candidate, package, product, snapshot, edition, through);
        if (package.Bathymetric) {
            await tx.Observations.ClearThrough(package.PackageId, through);
            return await jobs.EnqueueAsync(tx, ExportBathymetricSurface, new(Producer: new(candidate, product.DatasetName, product.PublishedEdition, edition, through), Manual: manual), package.PackageId, candidate);
        }
        var member = new EncMemberPlan(package.PackageId, package.PackageName, product.DatasetName, product.Spec, candidate, product.PublishedEdition,
            product.PublishedUpdate, edition, 0, snapshot!.Value, through, null);
        return await jobs.EnqueueAsync(tx, ExportDataset, new(Member: member), package.PackageId, candidate);
    }

    internal async Task<Guid> EnqueueValidationAsync(WorkflowTransaction tx, PackageSnapshot package, ProductSnapshot product) {
        var candidate = product.Current!;
        Require(product.CanValidate);
        var member = new EncMemberPlan(package.PackageId, package.PackageName, product.DatasetName, product.Spec, candidate.CandidateId, candidate.BaseEdition, candidate.BaseUpdate,
            candidate.Edition, candidate.Update, candidate.SnapshotId!.Value, candidate.SourceThroughUtc, product.ExchangeId);
        await tx.Packages.SetStatus(candidate.CandidateId, LifecycleStatus.Exported);
        return await jobs.EnqueueAsync(tx, ValidateDataset, new(Member: member), package.PackageId, candidate.CandidateId);
    }
}
