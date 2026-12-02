using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    internal async Task<JobReceipt?> CompleteMaintenanceAsync(Guid jobId, JobLease lease, string workerSid, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || !IsMaintenanceJob(job.JobType) || job.OperationId != lease.OperationId ||
            !await OwnsAttemptAsync(db, tx, job, lease, workerSid, token))
            return null;

        if (await ReadCompletionAsync(db, tx, lease.LeaseId, token) is not null)
            return new(ScheduledJobState.Succeeded);
        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;

        await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Succeeded, CompletedReceipt, null, token);
        await tx.CommitAsync(CancellationToken.None);
        return new(ScheduledJobState.Succeeded);
    }
}
