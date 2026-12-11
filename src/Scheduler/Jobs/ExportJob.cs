using System.Text;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Scheduler.Execution;
using ProductCatalogue.Scheduler.Execution.ENC;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Executes the snapshot preparation or member compilation stage of ExportDataset.</summary>
/// <param name="client">Authenticated API client for the leased compiler input.</param>
/// <param name="snapshots">Builds the source snapshot when the API assigns that stage.</param>
/// <param name="compiler">Compiles the independently versioned ENC member.</param>
/// <param name="logger">Reports compilation progress and artifact counts.</param>
internal sealed class ExportJob(ProductCatalogueClient client, EncSnapshotBuilder snapshots, IExportEngine compiler, ILogger<ExportJob> logger)
{
    /// <summary>Uses the verified plan to select snapshot preparation or compilation and prepares the result receipt.</summary>
    /// <param name="job">The leased export attempt.</param>
    /// <param name="plan">The verified execution plan, including a snapshot when source preparation is required.</param>
    /// <param name="token">Cancels work when the lease or execution deadline expires.</param>
    /// <returns>The snapshot receipt or compiler artifacts for the worker to submit.</returns>
    internal async Task<JobExecutionResult> RunAsync(ClaimedJob job, JobLeaseStatus plan, CancellationToken token) {
        if (plan.Snapshot is { } snapshotPlan)
            return await snapshots.BuildAsync(job, snapshotPlan, token);

        var (member, root, input) = await EncMemberWorkspace.PrepareAsync(client, job, "source.yaml", logger, token);
        var yaml = await File.ReadAllTextAsync(input, Encoding.Unicode, token);
        if (string.IsNullOrWhiteSpace(yaml) || member.ExchangeSetId.HasValue)
            throw new InvalidDataException("Compiler input must identify only the verified ENC snapshot.");

        logger.LogInformation("Compiler execution started. JobId: {JobId}. DatasetName: {DatasetName}. Edition: {Edition}. Update: {Update}.", job.JobId, member.DatasetName, member.Edition, member.Update);
        var result = await compiler.ExportAsync(new(member.DatasetName, Enum.Parse<ProductSpecification>(member.Specification),
            member.Edition, member.Update, root, yaml, SourceDatasetName: member.SourceDatasetName), token);
        var parts = result.Artifacts.Select(a => new ProductCatalogueClient.EncPart(a.Kind.ToString(), a.FileName, a.Content)).ToArray();
        logger.LogInformation("Compiler execution completed. JobId: {JobId}. ArtifactCount: {ArtifactCount}.", job.JobId, parts.Length);
        return new(Parts: parts);
    }
}
