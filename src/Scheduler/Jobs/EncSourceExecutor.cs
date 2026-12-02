using ArcGIS.Core.Data;
using ProductCatalogue.Contracts;
using S100FC.ProductCatalogue;
using S100FC.YAML;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Reads the ENC archive and builds source snapshots on the process-owned ArcGIS lane.</summary>
internal sealed class EncSourceExecutor(IConfiguration configuration, ILogger<EncSourceExecutor> logger) : IDisposable
{
    private IProductManager? _manager;

    /// <summary>Initializes the read-only S-128 catalogue and the source connections registered there.</summary>
    internal async Task InitializeAsync() {
        EncDetectionPerformance.Configure(configuration[EncDetectionPerformance.ConfigurationKey]);
        var path = configuration["Connections:S128Connection"];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Configure the Scheduler's read-only S-128 connection.");
        var uri = new Uri(path);
        _manager = await ProductManagerGDB.CreateInstanceAsync(() =>
            string.Equals(Path.GetExtension(path), ".gdb", StringComparison.OrdinalIgnoreCase)
                ? new Geodatabase(new FileGeodatabaseConnectionPath(uri))
                : new Geodatabase(new DatabaseConnectionFile(uri)), "Scheduler");
    }

    /// <summary>Executes only a source scan or a versioned snapshot issued by ProductCatalogue.</summary>
    internal async Task<JobExecutionResult?> RunAsync(ClaimedJob job, JobLeaseStatus plan, CancellationToken token) {
        var catalogue = _manager?.ElectronicProductManager ?? throw new InvalidOperationException("The ENC source reader is unavailable.");
        if (job.JobType == ScheduledJobType.ExportDataset && plan.Snapshot is { } snapshotPlan) {
            logger.LogInformation("Building source snapshot. JobId: {JobId}. DatasetName: {DatasetName}. Edition: {Edition}. ThroughUtc: {ThroughUtc}.", job.JobId, snapshotPlan.DatasetName, snapshotPlan.Edition, snapshotPlan.ThroughUtc);
            // DPC owns archive comparisons. A snapshot only reads the current source for the reserved dataset.
            var required = snapshotPlan.RequiredFeatures.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            logger.LogInformation("Reading verified ENC source geometry and attributes. JobId: {JobId}. RequiredFeatureCount: {RequiredFeatureCount}.", job.JobId, required.Length);
            var snapshot = await catalogue.CreateVerifiedExportSnapshotAsync(snapshotPlan.DatasetName,
                snapshotPlan.InitialDataset ? ExportTypes.NewDataset : ExportTypes.NewEdition, snapshotPlan.Edition, 0, required, token);
            logger.LogInformation("Serializing ENC source snapshot. JobId: {JobId}.", job.JobId);
            var yaml = snapshot.Dataset.Serialize();
            if (snapshot.SuppressedMetadataSurfaces.Count > 0)
                yaml = EncMetadataSurfaceYamlCleanup.RemoveSuppressedSurfaces(yaml, snapshot.SuppressedMetadataSurfaces);
            var included = snapshot.IncludedChangedFeatureIds.ToArray();
            string[]? priorMembers = null;
            if (snapshotPlan.PriorPublishedEdition is { } published) {
                var knownIncluded = included.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var removed = snapshotPlan.PriorMembershipCandidates
                    .Where(id => !knownIncluded.Contains(id))
                    .Concat(snapshotPlan.PriorExplicitRemovals)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                priorMembers = [];
                if (removed.Length > 0) {
                    var prior = await catalogue.GetLatestDatasetYAML(snapshotPlan.DatasetName, published);
                    if (string.IsNullOrWhiteSpace(prior.yaml))
                        throw new InvalidDataException("A published ENC snapshot is required to verify removal membership.");
                    priorMembers = EncSnapshotMembership.FindSourceMembers(prior.yaml, removed).ToArray();
                }
            }
            logger.LogInformation("Source snapshot ready. JobId: {JobId}. IncludedFeatureCount: {IncludedFeatureCount}.", job.JobId, included.Length);
            return new(Request: new(job.Lease, Snapshot: new(job.Lease, yaml, included, []) { PriorPublishedMembers = priorMembers }));
        }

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
        await using var history = bounds.Length == 0 ? null : archive.OpenArchiveScan(bounds.Min(), scan.ThroughUtc, bounds);

        var changes = new List<EncSourceChange>();
        foreach (var name in initial.Keys.Concat(replay.Keys).Distinct(StringComparer.OrdinalIgnoreCase)) {
            token.ThrowIfCancellationRequested();
            var replayWindow = replay.GetValueOrDefault(name);
            var lower = replayWindow?.AfterUtc ?? scan.AfterUtc;
            var rows = replayWindow is null ? initial[name] : await history!.ReadAsync(lower, name, token);
            var observed = ReadChanges(rows);
            var changesSinceSnapshot = replayWindow?.SnapshotUtc is { } previous && previous < scan.ThroughUtc
                ? ReadChanges(await history!.ReadAsync(previous, name, token)) : [];
            changes.Add(new(name, lower, changesSinceSnapshot, observed));
        }
        logger.LogInformation("ENC archive scan completed. JobId: {JobId}. DatasetCount: {DatasetCount}.", job.JobId, changes.Count);
        return new(Request: new(job.Lease, Changes: changes.ToArray()));
    }

    private static EncFeatureChange[] ReadChanges(Dictionary<string, ArchiveRow> rows) =>
        rows.Select(row => new EncFeatureChange(row.Key, row.Value.Code,
            row.Value.EditDate is { Kind: DateTimeKind.Utc } utc ? utc : throw new InvalidDataException("Archive edit lacks a UTC timestamp."),
            row.Value.Deleted, row.Value.CurrentInProduct, EncArchiveChanges.GetObservedAttributePaths(row.Value).ToArray()))
            .Where(row => row.Paths.Length != 0).ToArray();

    /// <inheritdoc/>
    public void Dispose() => (_manager as IDisposable)?.Dispose();
}
