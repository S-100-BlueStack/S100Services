using ProductCatalogue.Contracts;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Verifies independent leased recurrences for reconciliation behind API-owned domain services.</summary>
public sealed class ScheduledMaintenanceSqlTests
{
    /// <summary>History and finalization have separate admission, and only the owning worker can complete a maintenance job.</summary>
    [DpcSqlFact]
    public async Task MaintenanceUsesIndependentLeasesAndIdempotentReceipts() {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        var queue = db.CreateScheduledJobs();
        const string sid = "S-1-5-21-1-2-3-1001";
        var history = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ReconcileProductHistory), sid, default));
        var publish = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ReconcileAcceptedPackages), sid, default));
        Assert.NotEqual(history.JobId, publish.JobId);
        Assert.Null(await queue.ClaimAsync(Request(ScheduledJobType.ReconcileProductHistory), sid, default));
        Assert.Null(await queue.CompleteMaintenanceAsync(history.JobId, publish.Lease, sid, default));
        var result = await queue.CompleteMaintenanceAsync(history.JobId, history.Lease, sid, default);
        Assert.Equal(ScheduledJobState.Succeeded, result?.State);
        Assert.Equal(result, await queue.CompleteMaintenanceAsync(history.JobId, history.Lease, sid, default));
        Assert.True(await queue.CancelAsync(publish.JobId, default));
        Assert.Null(await queue.CompleteMaintenanceAsync(publish.JobId, publish.Lease, sid, default));
    }

    private static ClaimJobRequest Request(ScheduledJobType type) => new(Guid.NewGuid(), Guid.NewGuid(), type);
}
