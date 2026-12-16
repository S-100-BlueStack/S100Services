using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.Scheduling;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Detection;

/// <summary>Freezes scan windows and schedules eligible exports while committing detector observations.</summary>
public sealed class DetectionService(WorkflowDatabase database, IS128Catalogue catalogue, IConfiguration configuration,
    IOptionsMonitor<SendToIcEncOptions> profiles, JobService jobs, ExportService exports)
{
    /// <summary>Freeze detector windows at enqueue. Only the matching successful receipt moves the checkpoint.</summary>
    internal Task<Guid> EnqueueAsync(EnqueueRecurringJob request, CancellationToken token) => database.Write(token, async tx => {
        var type = request.JobType;
        Require(type is DetectENCChanges or DetectBathymetricSurfaceChanges && request.RequestId != Guid.Empty);
        if (await tx.Jobs.FindOperation(request) is Guid prior)
            return prior;
        Require(await tx.Jobs.FindActive(type) == null);
        var through = await tx.Now();
        var last = await tx.Observations.Checkpoint(type.ToString());
        Require(!last.HasValue || last < through);
        if (type == DetectBathymetricSurfaceChanges)
            return await jobs.EnqueueAsync(tx, type, new(BathyScan: new(last, through)), operation: request.RequestId);
        var baseline = DpcArchiveBaseline.Resolve(DpcArchiveBaseline.ReadConfigured(configuration, through.UtcDateTime),
            (await tx.Observations.Checkpoint(DpcArchiveBaseline.StateKey))?.UtcDateTime);
        if (baseline.HasValue) await tx.Observations.Advance(DpcArchiveBaseline.StateKey, baseline.Value);
        var after = DpcArchiveBaseline.Clamp(last?.UtcDateTime ?? baseline ?? EncChangeSummary.GetCopenhagenDayStartUtc(through.UtcDateTime), baseline);
        var replay = (await tx.Packages.List()).Where(package => !package.Bathymetric && package.ReplayFromUtc.HasValue)
            .Select(package => new EncSourceWindow(package.PackageName, DpcArchiveBaseline.Clamp(package.ReplayFromUtc!.Value.UtcDateTime, baseline),
                package.Products.Min(x => x.Current?.SourceThroughUtc)?.UtcDateTime))
            .Where(w => w.AfterUtc < through.UtcDateTime).Select(w => w.SnapshotUtc <= w.AfterUtc ? w with { SnapshotUtc = null } : w).ToArray();
        return await jobs.EnqueueAsync(tx, type, new(Scan: new(after, through.UtcDateTime, replay)), operation: request.RequestId);
    });

    /// <summary>Persist every observation, including held and busy packages, before moving the detector watermark.</summary>
    internal async Task ApplyScanAsync(WorkflowTransaction tx, Job job, CompleteJobRequest request) {
        var enc = job.Plan.Scan;
        var through = enc == null ? job.Plan.BathyScan!.ThroughUtc : new DateTimeOffset(enc.ThroughUtc);
        var changes = new Dictionary<string, EncSourceChange?>(StringComparer.OrdinalIgnoreCase);
        if (enc != null) {
            Require(request.Changes is { Length: <= 10000 } && request.BathymetricChanges == null);
            foreach (var item in request.Changes!)
                Require(item != null && ValidSource(item, enc) && item.Changes.Length + item.SinceSnapshot.Length > 0 && changes.TryAdd(item.DatasetName, item));
        }
        else {
            Require(request.BathymetricChanges is { Length: <= 10000 } && request.Changes == null &&
                (job.Plan.BathyScan!.AfterUtc.HasValue || request.BathymetricChanges.Length == 0));
            foreach (var name in request.BathymetricChanges!) {
                Require(Membership.ValidName(name));
                changes.TryAdd(name, null);
            }
        }
        foreach (var (name, change) in changes) {
            var package = await tx.Packages.LoadOne(name);
            Require(package.Bathymetric == (enc == null));
            if (change != null) {
                var latest = change.Changes.Concat(change.SinceSnapshot).Max(x => x.EditedAtUtc);
                if (latest <= package.Products.Min(x => x.Current?.SourceThroughUtc)?.UtcDateTime) continue;
            }
            await tx.Observations.Append(package.PackageId, through, change);
            await tx.Packages.Record(package.PackageId, "ChangesDetected", job.WorkerSid!);
        }
        await tx.Observations.Advance(job.JobType.ToString(), through);
        foreach (var package in (await tx.Packages.List()).Where(package => package.Bathymetric == (enc == null) && !package.ExportFailed)) {
            if (package.Bathymetric && package.Pending == null && package.ReplayFromUtc is { } replay && profiles.ModeFor(package) == SendToIcEncMode.Live) {
                await tx.Observations.ReplaySurface(package.PackageId, replay);
                package.Pending = replay;
            }
            if (!package.Pending.HasValue) continue;
            if (!package.Project(profiles.ModeFor(package)).AvailableActions.Contains(PackageAction.Export) || !Membership.Matches(package, catalogue.Members)) continue;
            if (package.Products.Any(x => x.Current?.Status == LifecycleStatus.Error && x.Current.SourceThroughUtc >= package.Pending)) continue;
            await exports.EnqueueAsync(tx, package, false);
        }
    }

    private static bool ValidSource(EncSourceChange source, EncScanPlan plan) {
        var replay = plan.Replay.SingleOrDefault(r => string.Equals(r.DatasetName, source.DatasetName, StringComparison.OrdinalIgnoreCase));
        return Membership.ValidName(source.DatasetName) && source.AfterUtc == (replay?.AfterUtc ?? plan.AfterUtc) &&
            ValidChanges(source.Changes, source.AfterUtc, plan.ThroughUtc) &&
            (replay?.SnapshotUtc is { } snapshot
                ? ValidChanges(source.SinceSnapshot, snapshot, plan.ThroughUtc) : source.SinceSnapshot is { Length: 0 });
    }

    private static bool ValidChanges(EncFeatureChange[]? changes, DateTime after, DateTime through) =>
        changes is { Length: <= 100_000 } && changes.All(change => change is not null && Guid.TryParse(change.FeatureId, out _) &&
            change.Code is { Length: > 0 and <= 200 } && change.EditedAtUtc.Kind == DateTimeKind.Utc &&
            change.EditedAtUtc > after && change.EditedAtUtc <= through && change.Paths is { Length: > 0 and <= 500 } &&
            change.Paths.All(path => path is { Length: > 0 and <= 1000 }));
}
