using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Database;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>System-only transaction boundary. Shared readers and serialized mutations see the same membership and queue facts.</summary>
public sealed class WorkflowDatabase(DbConnectionFactory factory)
{
    static WorkflowDatabase() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    /// <summary>Hold a shared lock for the duration of a consistent read.</summary>
    internal Task<T> Read<T>(CancellationToken token, Func<WorkflowTransaction, Task<T>> action) => Run(token, action, true);

    /// <summary>Commit all repository changes together, including job receipts and follow-up reservations.</summary>
    internal Task<T> Write<T>(CancellationToken token, Func<WorkflowTransaction, Task<T>> action) => Run(token, action, false);

    /// <summary>Transaction-owned locks coordinate multiple API hosts. Native reads, verification and file uploads occur outside this boundary.</summary>
    private async Task<T> Run<T>(CancellationToken token, Func<WorkflowTransaction, Task<T>> action, bool read) {
        using var db = (SqlConnection)factory.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var session = new SqlSession(db, tx, token);
        await session.Exec("""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource='ProductCatalogue.Workflow', @LockMode=@Mode,
                @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Workflow transaction unavailable', 1;
            """, new { Mode = read ? "Shared" : "Exclusive" });
        var result = await action(new WorkflowTransaction(session));
        token.ThrowIfCancellationRequested();
        await tx.CommitAsync(CancellationToken.None);
        return result;
    }
}

/// <summary>All repositories share one connection, transaction and cancellation token. Do not retain them beyond the callback.</summary>
internal sealed class WorkflowTransaction(SqlSession db)
{
    internal PackageRepository Packages { get; } = new(db);
    internal ObservationRepository Observations { get; } = new(db);
    internal JobRepository Jobs { get; } = new(db);
    internal DeliveryRepository Deliveries { get; } = new(db);
    internal ArtifactRepository Artifacts { get; } = new(db);
    internal DashboardRepository Dashboard { get; } = new(db);

    /// <summary>Use the server clock for lease and observation boundaries across API hosts.</summary>
    internal Task<DateTimeOffset> Now() => db.Now();
}
