using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution.ENC;
using S100FC.ProductCatalogue;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Executes the recurring ENC archive scan for the exact API-issued UTC window.</summary>
/// <param name="source">Shared initialized read-only ENC catalogue.</param>
/// <param name="logger">Reports scan progress and affected dataset counts.</param>
internal sealed class DetectENCChangesJob(EncSourceReader source, ILogger<DetectENCChangesJob> logger)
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
        var initial = scan.Windows.Any(w => w.AfterUtc == scan.AfterUtc) && scan.AfterUtc < scan.ThroughUtc
            ? await archive.ReadPendingEditsAsync(scan.AfterUtc, scan.ThroughUtc, token) : [];
        var bounds = scan.Windows.Select(w => w.AfterUtc).Where(bound => bound != scan.AfterUtc && bound < scan.ThroughUtc).Distinct().ToArray();
        var changes = new List<EncSourceChange>();
        await using (var history = bounds.Length == 0 ? null : archive.OpenArchiveScan(bounds.Min(), scan.ThroughUtc, bounds)) {
            foreach (var window in scan.Windows) {
                token.ThrowIfCancellationRequested();
                var name = window.DatasetName;
                var lower = window.AfterUtc;
                var rows = lower == scan.AfterUtc ? initial.GetValueOrDefault(name) : await history!.ReadAsync(lower, name, token);
                if (rows == null) continue;
                var observed = ReadChanges(rows);
                if (observed.Length > 0) changes.Add(new(name, lower, observed));
            }
        }
        logger.LogInformation("ENC archive scan completed. JobId: {JobId}. DatasetCount: {DatasetCount}.", job.JobId, changes.Count);
        return new(Request: new(job.Lease, Changes: changes.ToArray()));
    }

    /// <summary>Converts net archive differences into UTC-stamped receipt evidence.</summary>
    private static EncFeatureChange[] ReadChanges(Dictionary<string, ArchiveRow> rows) =>
        rows.Select(row => new EncFeatureChange(row.Key, row.Value.Code,
            row.Value.EditDate is { Kind: DateTimeKind.Utc } utc ? utc : throw new InvalidDataException("Archive edit lacks a UTC timestamp."),
            row.Value.Deleted, row.Value.CurrentInProduct, EncArchiveChanges.GetObservedAttributePaths(row.Value).ToArray()))
            .Where(row => row.Paths.Length != 0).ToArray();
}
