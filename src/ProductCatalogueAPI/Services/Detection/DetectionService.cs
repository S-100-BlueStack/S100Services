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
        // A newly discovered or temporarily unsynchronized package must not inherit the global scan watermark.
        var initial = (await tx.Observations.Checkpoint(DpcArchiveBaseline.InitialScanKey))?.UtcDateTime ??
            baseline ?? EncChangeSummary.GetCopenhagenDayStartUtc(through.UtcDateTime);
        await tx.Observations.Advance(DpcArchiveBaseline.InitialScanKey, initial);
        var after = DpcArchiveBaseline.Clamp(last?.UtcDateTime ?? initial, baseline);
        var members = catalogue.Members;
        var windows = (await tx.Packages.List()).Where(p => p.CanScanEnc && Membership.Matches(p, members))
            .Select(p => {
                var mode = profiles.ModeFor(p);
                return new EncSourceWindow(p.PackageName, DpcArchiveBaseline.Clamp(p.ScanAfter(initial, mode).UtcDateTime, baseline),
                    p.ReplayingSimulation(mode));
            })
            .Where(w => w.AfterUtc < through.UtcDateTime).ToArray();
        return await jobs.EnqueueAsync(tx, type, new(Scan: new(after, through.UtcDateTime, windows)), operation: request.RequestId);
    });

    /// <summary>Commit each eligible observation and its follow-up work together. Locked ENC packages keep their original scan cursor.</summary>
    internal async Task ApplyScanAsync(WorkflowTransaction tx, Job job, CompleteJobRequest request) {
        if (job.Plan.Scan is { } enc) {
            await ApplyEncScanAsync(tx, job, request, enc);
            return;
        }

        // Bathymetric detection retains its independent checkpoint and pending-observation rules.
        var through = job.Plan.BathyScan!.ThroughUtc;
        Require(request.BathymetricChanges is { Length: <= 10000 } && request.Changes == null &&
            (job.Plan.BathyScan.AfterUtc.HasValue || request.BathymetricChanges.Length == 0));
        foreach (var name in request.BathymetricChanges!.Distinct(StringComparer.OrdinalIgnoreCase)) {
            Require(Membership.ValidName(name));
            var package = await tx.Packages.LoadOne(name);
            Require(package.Bathymetric);
            await tx.Observations.Append(package.PackageId, through, null);
            await tx.Packages.Record(package.PackageId, "ChangesDetected", job.WorkerSid!);
        }
        await tx.Observations.Advance(job.JobType.ToString(), through);
        foreach (var package in (await tx.Packages.List()).Where(p => p.Bathymetric && !p.ExportFailed)) {
            if (package.Pending == null && package.ReplayFromUtc is { } replay && profiles.ModeFor(package) == SendToIcEncMode.Live) {
                await tx.Observations.ReplaySurface(package.PackageId, replay);
                package.Pending = replay;
            }
            if (!package.Pending.HasValue) continue;
            if (!package.Actions(profiles.ModeFor(package)).Contains(PackageAction.Export) || !Membership.Matches(package, catalogue.Members)) continue;
            if (package.Products.Any(x => x.Current?.Status == LifecycleStatus.Error && x.Current.SourceThroughUtc >= package.Pending)) continue;
            await exports.EnqueueAsync(tx, package, false);
        }
    }

    /// <summary>Ignore packages that became locked or changed their observation boundary after the scan was queued.</summary>
    private async Task ApplyEncScanAsync(WorkflowTransaction tx, Job job, CompleteJobRequest request, EncScanPlan plan) {
        Require(request.Changes is { Length: <= 10000 } && request.BathymetricChanges == null);
        var windows = plan.Windows.ToDictionary(w => w.DatasetName, StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<string, EncSourceChange>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in request.Changes!) {
            Require(item != null && Membership.ValidName(item.DatasetName) && windows.TryGetValue(item.DatasetName, out var window) &&
                item.AfterUtc == window.AfterUtc && ValidChanges(item.Changes, window.AfterUtc, plan.ThroughUtc) &&
                item.Changes.Length > 0 && changes.TryAdd(item.DatasetName, item));
        }
        var initial = (await tx.Observations.Checkpoint(DpcArchiveBaseline.InitialScanKey))!.Value;
        var baseline = (await tx.Observations.Checkpoint(DpcArchiveBaseline.StateKey))?.UtcDateTime;
        var through = new DateTimeOffset(plan.ThroughUtc);
        var members = catalogue.Members;
        foreach (var package in await tx.Packages.List()) {
            if (!package.CanScanEnc || !windows.TryGetValue(package.PackageName, out var window) || !Membership.Matches(package, members)) continue;
            var mode = profiles.ModeFor(package);
            if (window.ReplayUnpublished != package.ReplayingSimulation(mode) ||
                window.AfterUtc != DpcArchiveBaseline.Clamp(package.ScanAfter(initial, mode).UtcDateTime, baseline)) continue;

            if (!changes.TryGetValue(package.PackageName, out var change)) {
                if (package.Pending.HasValue) {
                    // Net edits may have been reverted while a failed snapshot waited for recovery.
                    await tx.Observations.ClearThrough(package.PackageId, through);
                    await tx.Packages.SetExportFailure(package.PackageId, false);
                    if (package.Products.All(x => x.Current == null)) await tx.Observations.SetReplay(package.PackageId, null);
                }
                await tx.Observations.InspectEnc(package.PackageId, through, window.ReplayUnpublished);
                continue;
            }

            // A failed snapshot is not retried on the same archive edits. Keep its exact evidence for manual recovery.
            if (package.Pending is { } pending && change.Changes.All(c => c.EditedAtUtc <= pending.UtcDateTime)) continue;
            if (!package.Products.All(p => p.CanReserveEdition)) continue;
            await tx.Observations.ReplaceEncObservation(package.PackageId, through, change);
            package.Pending = through;
            package.ReplayFromUtc ??= change.AfterUtc;
            package.ExportFailed = false;
            await tx.Packages.Record(package.PackageId, "ChangesDetected", job.WorkerSid!);
            await exports.EnqueueAsync(tx, package, false, replayUnpublished: window.ReplayUnpublished);
        }
        await tx.Observations.Advance(job.JobType.ToString(), through);
    }

    private static bool ValidChanges(EncFeatureChange[]? changes, DateTime after, DateTime through) =>
        changes is { Length: <= 100_000 } && changes.All(change => change is not null && Guid.TryParse(change.FeatureId, out _) &&
            change.Code is { Length: > 0 and <= 200 } && change.EditedAtUtc.Kind == DateTimeKind.Utc &&
            change.EditedAtUtc > after && change.EditedAtUtc <= through && change.Paths is { Length: > 0 and <= 500 } &&
            change.Paths.All(path => path is { Length: > 0 and <= 1000 }));
}
