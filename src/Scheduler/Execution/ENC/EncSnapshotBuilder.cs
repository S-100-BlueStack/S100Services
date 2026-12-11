using ProductCatalogue.Contracts;
using S100FC.ProductCatalogue;
using S100FC.YAML;

namespace ProductCatalogue.Scheduler.Execution.ENC;

/// <summary>Builds the verified source snapshot used by the ENC export job.</summary>
/// <param name="source">Shared initialized read-only ENC catalogue.</param>
/// <param name="logger">Reports snapshot progress and membership counts.</param>
internal sealed class EncSnapshotBuilder(EncSourceReader source, ILogger<EncSnapshotBuilder> logger)
{
    /// <summary>Reads the reserved dataset and prepares the snapshot receipt without comparing archive versions.</summary>
    /// <param name="job">The export attempt owning the snapshot.</param>
    /// <param name="snapshotPlan">The fixed source, version and membership requirements verified by the API.</param>
    /// <param name="token">Cancels source reads when the execution lease expires.</param>
    /// <returns>The prepared snapshot receipt.</returns>
    internal async Task<JobExecutionResult> BuildAsync(ClaimedJob job, EncSnapshotPlan snapshotPlan, CancellationToken token) {
        var catalogue = source.Catalogue;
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
}
