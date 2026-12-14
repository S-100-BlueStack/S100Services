using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution.ENC;
using S100FC.ProductCatalogue;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Executes the recurring ENC archive scan for the exact API-issued UTC window.</summary>
/// <param name="source">Shared initialized read-only ENC catalogue.</param>
/// <param name="client">Submits source state changes to ProductCatalogue.</param>
/// <param name="logger">Reports scan progress and affected dataset counts.</param>
internal sealed class DetectENCChangesJob(EncSourceReader source, ProductCatalogueClient client, ILogger<DetectENCChangesJob> logger)
{
    /// <summary>Compares archive versions and prepares the change receipt without advancing a local checkpoint.</summary>
    /// <param name="job">The leased ENC detection attempt.</param>
    /// <param name="plan">The verified scan and replay windows.</param>
    /// <param name="token">Cancels archive reads when the lease or execution deadline expires.</param>
    /// <returns>The observed changes, or null when no scan was assigned.</returns>
    internal async Task<JobExecutionResult?> RunAsync(ClaimedJob job, JobLeaseStatus plan, CancellationToken token) {
        var catalogue = source.Catalogue;
        var scan = plan.Scan;
        if (job.JobType != ScheduledJobType.DetectENCChanges || scan is null)
            return null;
        if (catalogue is not IArchiveScanSource archive)
            throw new InvalidOperationException("The catalogue does not implement exact UTC archive comparisons.");

        logger.LogInformation("Reading ENC archive changes. JobId: {JobId}. AfterUtc: {AfterUtc}. ThroughUtc: {ThroughUtc}.", job.JobId, scan.AfterUtc, scan.ThroughUtc);
        var initial = scan.AfterUtc < scan.ThroughUtc
            ? await archive.ReadPendingEditsAsync(scan.AfterUtc, scan.ThroughUtc, token) : [];
        var replay = scan.Replay.ToDictionary(w => w.DatasetName, StringComparer.OrdinalIgnoreCase);
        var bounds = replay.Values.SelectMany(w => w.SnapshotUtc.HasValue ? new[] { w.AfterUtc, w.SnapshotUtc.Value } : [w.AfterUtc])
            .Where(bound => bound < scan.ThroughUtc).Distinct().ToArray();
        var changes = new List<EncSourceChange>();
        await using (var history = bounds.Length == 0 ? null : archive.OpenArchiveScan(bounds.Min(), scan.ThroughUtc, bounds)) {
            foreach (var name in initial.Keys.Concat(replay.Keys).Distinct(StringComparer.OrdinalIgnoreCase)) {
                token.ThrowIfCancellationRequested();
                var replayWindow = replay.GetValueOrDefault(name);
                var lower = replayWindow?.AfterUtc ?? scan.AfterUtc;
                var rows = replayWindow is null ? initial[name] : await history!.ReadAsync(lower, name, token);
                var observed = ReadChanges(rows);
                var changesSinceSnapshot = replayWindow?.SnapshotUtc is { } previous && previous < scan.ThroughUtc
                    ? ReadChanges(await history!.ReadAsync(previous, name, token)) : [];
                if (replayWindow?.SnapshotUtc is not null ? changesSinceSnapshot.Length > 0 : observed.Length > 0)
                    changes.Add(new(name, lower, changesSinceSnapshot, observed));
            }
        }
        var blocked = scan.BlockedDatasetNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var eligible = changes.Select(change => change.DatasetName).Where(name => !blocked.Contains(name)).ToArray();
        logger.LogInformation("ENC archive scan completed. JobId: {JobId}. DatasetCount: {DatasetCount}. StateUpdateCount: {StateUpdateCount}.",
            job.JobId, changes.Count, eligible.Length);
        if (eligible.Length > 0)
            await client.MarkEncChangesDetectedAsync(eligible, token);
        return new(Request: new(job.Lease, Changes: changes.ToArray()));
    }

    /// <summary>Converts net archive differences into UTC-stamped receipt evidence.</summary>
    private static EncFeatureChange[] ReadChanges(Dictionary<string, ArchiveRow> rows) =>
        rows.Select(row => new EncFeatureChange(row.Key, row.Value.Code,
            row.Value.EditDate is { Kind: DateTimeKind.Utc } utc ? utc : throw new InvalidDataException("Archive edit lacks a UTC timestamp."),
            row.Value.Deleted, row.Value.CurrentInProduct, EncArchiveChanges.GetObservedAttributePaths(row.Value).ToArray()))
            .Where(row => row.Paths.Length != 0).ToArray();
}
