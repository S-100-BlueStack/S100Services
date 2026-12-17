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
    /// <summary>Read the latest exact net observation. Locked packages never append overlapping deltas.</summary>
    private static async Task<EncFeatureChange[]> ReadChangesAsync(WorkflowTransaction tx, PackageSnapshot package, DateTimeOffset through) {
        var rows = await tx.Observations.Changes(package.PackageId, through);
        return rows.SelectMany(s => s.Changes).GroupBy(c => c.FeatureId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(c => c.EditedAtUtc)!).ToArray();
    }

    /// <summary>Queue one shared ENC snapshot or a standalone bathymetric reservation.</summary>
    internal async Task<Guid> EnqueueAsync(WorkflowTransaction tx, PackageSnapshot package, bool manual, bool force = false, bool replayUnpublished = false) {
        var through = package.Pending ?? (package.Initial && !manual ? package.Baseline : null) ??
            (!manual && !package.Bathymetric ? package.SourceThroughUtc : null) ?? await tx.Now();
        await tx.Packages.SetExportFailure(package.PackageId, false);
        if (package.Bathymetric) return await ReserveAsync(tx, package, package.Primary, null, through, manual);
        Require(package.CanScanEnc && package.Products.All(p => p.CanReserveEdition));
        var changes = await ReadChangesAsync(tx, package, through);
        var plan = new EncSnapshotPlan(package.PackageName, package.Primary.NextEdition, package.Primary.PublishedEdition == 0,
            changes.Where(c => c.CurrentInProduct && !c.Deleted).Select(c => c.FeatureId).ToArray(), through.UtcDateTime) {
            PriorPublishedEdition = package.Primary.PublishedEdition > 0 && package.Primary.Current == null ? package.Primary.PublishedEdition : null,
            PriorMembershipCandidates = changes.Select(c => c.FeatureId).ToArray(),
            PriorExplicitRemovals = changes.Where(c => !c.CurrentInProduct || c.Deleted).Select(c => c.FeatureId).ToArray()
        };
        return await jobs.EnqueueAsync(tx, ExportDataset, new(package.Identities, Snapshot: plan, Force: force, Manual: manual, ReplayUnpublished: replayUnpublished), package.PackageId);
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
            var previous = await tx.Observations.LatestSnapshot(package.PackageId);
            foreach (var snapshot in package.Products.Select(x => x.Current?.SnapshotId).Append(previous).OfType<Guid>().Distinct()) {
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
        Require(package.CompleteMembership && !package.Protected);
        if (!job.Plan.Manual && !job.Plan.Force && relevant.Length == 0) {
            await tx.Observations.ClearThrough(package.PackageId, through);
            // The inspected range had no actual source membership change. Do not advance the admitted production cutoff.
            await tx.Observations.InspectEnc(package.PackageId, through, job.Plan.ReplayUnpublished);
            if (package.Products.All(x => x.Current == null))
                await tx.Observations.SetReplay(package.PackageId, null);
            return;
        }
        var id = Guid.NewGuid();
        var initial = await tx.Observations.Checkpoint(DpcArchiveBaseline.InitialScanKey);
        var lower = package.ReplayFromUtc ?? package.ScanThroughUtc ?? initial ?? new DateTimeOffset(EncChangeSummary.GetCopenhagenDayStartUtc(plan.ThroughUtc));
        if (lower > through) lower = through;
        var summary = EncChangeSummary.SerializeManual(package.PackageName, lower.UtcDateTime, plan.ThroughUtc, relevant);
        var peer = package.Products.Single(x => x.Spec == "S57");
        await tx.Observations.SaveSnapshot(id, package.PackageId, through, result.Yaml, summary, package.Primary.ProductId, peer.ProductId);
        foreach (var product in package.Products) await ReserveAsync(tx, package, product, id, through, job.Plan.Manual);
        await tx.Observations.AdmitEnc(package.PackageId, through, lower);
        await tx.Observations.ClearThrough(package.PackageId, through);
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
