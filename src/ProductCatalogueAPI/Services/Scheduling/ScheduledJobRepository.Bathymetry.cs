using Dapper;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    /// <summary>Commits reservations and the scan checkpoint together under the same bathymetric lease.</summary>
    internal Task<JobReceipt?> SubmitBathymetricScanAsync(Guid id, string sid, BathymetricScanResult result,
        (string DatasetName, int PublishedEdition, int PublishedUpdate)[] products, CancellationToken token) =>
        CompleteWorkflowAsync(id, result.Lease, sid, ScheduledJobType.DetectBathymetricChanges, async (db, tx, _) => {
            var job = await LockJobAsync(db, tx, id, token);
            if (job?.ScanPlan() != result.Window || await ReadCheckpointAsync(db, tx, token) != result.Window.AfterUtc)
                return false;

            if (products.Length > 0 && (!options.Value.BathymetricProducerEnabled || await ProductExternalExportRepository.StartAsync(db, tx, products, job.OperationId,
                ProductSpecification.S102, ExportEngineKind.Hdf5, "Bathymetric Scheduler", token) is null))
                return false;

            await db.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.JobRunState(job_name, last_successful_run_utc)
                SELECT @Key, CONVERT(datetime2(7), scan_through_utc) FROM dbo.ScheduledJob WHERE job_id = @Id;
                """, new { Key = BathymetricCheckpointKey, Id = id }, tx, cancellationToken: token));
            return true;
        }, token, ScheduledJobRepository.HashWorkflowResult(result));
}
