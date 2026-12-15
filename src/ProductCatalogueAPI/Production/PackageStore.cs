using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Database;

namespace ProductCatalogueAPI.Production;

/// <summary>System-only transaction boundary. Shared readers and serialized mutations see the same membership and queue facts.</summary>
public sealed class PackageStore(DbConnectionFactory factory)
{
    static PackageStore() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    /// <summary>Transaction-owned locks coordinate multiple API hosts. Native reads, verification and file uploads occur outside this boundary.</summary>
    internal async Task<T> Run<T>(CancellationToken token, Func<Session, Task<T>> action, bool read = false) {
        using var db = (SqlConnection)factory.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var session = new Session(db, tx, token);
        await session.Exec("""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource='ProductCatalogue.Workflow', @LockMode=@Mode,
                @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Workflow transaction unavailable', 1;
            """, new { Mode = read ? "Shared" : "Exclusive" });
        var result = await action(session);
        token.ThrowIfCancellationRequested();
        await tx.CommitAsync(CancellationToken.None);
        return result;
    }
}

/// <summary>Scoped access to parameterized queries. Never retain a session after its transaction completes.</summary>
internal sealed partial class Session(SqlConnection db, SqlTransaction tx, CancellationToken token)
{
    private CommandDefinition Cmd(string sql, object? args) => new(sql, args, tx, cancellationToken: token);
    internal Task<int> Exec(string sql, object? args = null) => db.ExecuteAsync(Cmd(sql, args));
    internal Task<T> One<T>(string sql, object? args = null) => db.QuerySingleAsync<T>(Cmd(sql, args));
    internal Task<T?> Find<T>(string sql, object? args = null) => db.QuerySingleOrDefaultAsync<T>(Cmd(sql, args));
    internal async Task<T[]> Rows<T>(string sql, object? args = null) => (await db.QueryAsync<T>(Cmd(sql, args))).ToArray();
    internal Task<DateTimeOffset> Now() => One<DateTimeOffset>("SELECT CONVERT(datetimeoffset(7),SYSUTCDATETIME())");
    internal Task<PackageRow> Load(Guid id) => LoadOne(null, id);
    internal async Task<PackageRow> LoadOne(string? name, Guid? id = null) =>
        (await Packages(name, id)).SingleOrDefault() ?? throw new WorkflowConflict();

    private const string Candidates = """
        SELECT c.candidate_id,c.product_id,c.package_id,c.snapshot_id,c.base_edition,c.base_update,c.edition,c.update_number AS [Update],
            c.source_through_utc,c.status,c.validation_passed,c.outcome FROM dbo.Candidate c
        """;
    private const string Deliveries = """
        SELECT d.delivery_id,d.candidate_id,d.job_id,CASE d.mode WHEN 1 THEN 'Simulation' ELSE 'Live' END AS Mode,
            d.state,d.decision,d.reserved_at_utc,d.completed_at_utc,d.acknowledged_at_utc,d.evidence_reference,d.notice_reference,d.reason
        FROM dbo.CandidateDelivery d
        """;

    /// <summary>Fetch complete package views in one round trip, without reading files or job payloads.</summary>
    internal async Task<PackageRow[]> Packages(string? name = null, Guid? id = null) {
        using var data = await db.QueryMultipleAsync(Cmd($"""
            DECLARE @scope TABLE(id uniqueidentifier PRIMARY KEY);
            INSERT @scope SELECT package_id FROM dbo.Package WHERE (@Name IS NULL OR package_name=@Name) AND (@Id IS NULL OR package_id=@Id);
            SELECT p.*, (SELECT MAX(through_utc) FROM dbo.PendingObservation WHERE package_id=p.package_id) Pending,
                (SELECT through_utc FROM dbo.JobRunState WHERE job_name='DetectBathymetricSurfaceChanges') Baseline
            FROM dbo.Package p JOIN @scope s ON s.id=p.package_id ORDER BY p.package_name;
            SELECT p.*, a.artifact_id ExchangeId,c.repaired,
                (SELECT MAX(edition) FROM dbo.Candidate WHERE product_id=p.product_id AND outcome=2) LastRejected
            FROM dbo.Product p JOIN @scope s ON s.id=p.package_id
            LEFT JOIN dbo.Candidate c ON c.candidate_id=p.current_candidate_id
            LEFT JOIN dbo.CandidateArtifact a ON a.candidate_id=p.current_candidate_id AND a.kind='ExchangeSet'
            ORDER BY p.product_specification;
            {Candidates}
            JOIN dbo.Product p ON c.candidate_id=p.current_candidate_id JOIN @scope s ON s.id=p.package_id;
            {Deliveries}
            JOIN dbo.Product p ON d.candidate_id=p.current_candidate_id JOIN @scope s ON s.id=p.package_id ORDER BY d.reserved_at_utc,d.delivery_id;
            SELECT j.package_id,j.job_id,j.job_type FROM dbo.Job j JOIN @scope s ON s.id=j.package_id WHERE finished_at_utc IS NULL ORDER BY job_id;
            """, new { Name = name, Id = id }));
        var packages = (await data.ReadAsync<PackageRow>()).ToDictionary(p => p.PackageId);
        var products = await data.ReadAsync<ProductRow>();
        var candidates = (await data.ReadAsync<CandidateData>()).ToDictionary(c => c.CandidateId);
        var deliveries = (await data.ReadAsync<CandidateDelivery>()).ToLookup(d => d.CandidateId);
        foreach (var product in products) {
            if (product.CurrentCandidateId is Guid key) product.Current = candidates[key].View(deliveries[key]);
            packages[product.PackageId].Products.Add(product);
        }
        foreach (var job in await data.ReadAsync<ActiveJob>()) packages[job.PackageId].Jobs.Add(job);
        return packages.Values.ToArray();
    }

    internal async Task<ProductHistory> History(Guid product) {
        var transfers = (await Rows<CandidateDelivery>(Deliveries + " " + """
            JOIN dbo.Candidate c ON d.candidate_id=c.candidate_id WHERE c.product_id=@product ORDER BY reserved_at_utc
            """, new { product })).ToLookup(d => d.CandidateId);
        var candidates = await Rows<CandidateData>(Candidates + " WHERE c.product_id=@product ORDER BY source_through_utc,candidate_id", new { product });
        var events = await Rows<PackageHistory>("SELECT event_id,package_id,product_id,candidate_id,operation,status,at_utc,actor FROM dbo.PackageHistory WHERE product_id=@product ORDER BY event_id", new { product });
        return new(candidates.Select(c => c.View(transfers[c.CandidateId])).ToArray(), events);
    }

    /// <summary>Advance the command precondition and retain the exact members visible when the event occurred.</summary>
    internal async Task Record(Guid id, string operation, string actor, Guid? member = null) {
        await Exec("UPDATE dbo.Package SET held=held WHERE package_id=@id", new { id });
        var package = await Load(id);
        foreach (var p in package.Products.Where(p => member == null || p.ProductId == member))
            await Exec("""
                INSERT dbo.PackageHistory(package_id,product_id,candidate_id,operation,status,actor)
                VALUES(@id,@ProductId,@CurrentCandidateId,@operation,@status,@actor)
                """, new { id, p.ProductId, p.CurrentCandidateId, operation, status = package.StatusOf(p), actor });
    }

    /// <summary>Retire before replacing, preserving delivery, artifact, source and validation evidence.</summary>
    internal async Task Retire(ProductRow p, CandidateOutcome outcome, bool repair = false) {
        if (p.Protected && outcome is CandidateOutcome.Discarded or CandidateOutcome.Superseded) throw new WorkflowConflict();
        if (p.Current is { } candidate) {
            WorkflowConflict.Require(await Exec("UPDATE dbo.Candidate SET outcome=@outcome WHERE candidate_id=@CandidateId AND outcome IS NULL",
                new { candidate.CandidateId, outcome }) == 1);
        }
        await Exec("UPDATE dbo.Product SET current_candidate_id=NULL, repair=@repair WHERE product_id=@ProductId", new { p.ProductId, repair });
    }

    internal Task<int> ClearThrough(Guid id, DateTimeOffset through) =>
        Exec("DELETE dbo.PendingObservation WHERE package_id=@id AND through_utc<=@through", new { id, through });

    internal Task<Guid?> PackageFor(string name) =>
        Find<Guid?>("SELECT package_id FROM dbo.Product WHERE dataset_name=@name", new { name });

    private sealed record CandidateData(Guid CandidateId, Guid ProductId, Guid PackageId, Guid? SnapshotId, int BaseEdition, int BaseUpdate,
        int Edition, int Update, DateTimeOffset SourceThroughUtc, LifecycleStatus Status, bool? ValidationPassed, CandidateOutcome? Outcome)
    {
        internal Candidate View(IEnumerable<CandidateDelivery> deliveries) => new(CandidateId, ProductId, PackageId, SnapshotId,
            BaseEdition, BaseUpdate, Edition, Update, SourceThroughUtc, Status, ValidationPassed, Outcome, deliveries.ToArray());
    }
}

/// <summary>All attempts and their ordered events, including retired candidates.</summary>
public sealed record ProductHistory(Candidate[] Candidates, PackageHistory[] Events);