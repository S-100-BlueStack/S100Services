using ProductCatalogue.Contracts;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Verifies independent leased recurrences for reconciliation behind API-owned domain services.</summary>
public sealed class ScheduledMaintenanceSqlTests
{
    /// <summary>Only the owning worker can complete a finalization recurrence.</summary>
    [DpcSqlFact]
    public async Task MaintenanceUsesExactLeasesAndIdempotentReceipts() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        const string sid = "S-1-5-21-1-2-3-1001";
        var publish = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ReconcileAcceptedPackages), sid, default));
        Assert.Null(await queue.CompleteMaintenanceAsync(publish.JobId, publish.Lease, "S-1-5-21-1-2-3-1002", default));
        var result = await queue.CompleteMaintenanceAsync(publish.JobId, publish.Lease, sid, default);
        Assert.Equal(ScheduledJobState.Succeeded, result?.State);
        Assert.Equal(result, await queue.CompleteMaintenanceAsync(publish.JobId, publish.Lease, sid, default));

    }

    private static ClaimJobRequest Request(ScheduledJobType type) => new(Guid.NewGuid(), Guid.NewGuid(), type);
}
