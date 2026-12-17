using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Models;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Loads package snapshots and persists membership, current candidates and history.</summary>
internal sealed class PackageRepository(SqlSession db)
{
    internal Task<PackageSnapshot> Load(Guid id) => LoadOne(null, id);
    internal async Task<PackageSnapshot> LoadOne(string? name, Guid? id = null) =>
        (await List(name, id)).SingleOrDefault() ?? throw new WorkflowConflict();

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
    internal async Task<PackageSnapshot[]> List(string? name = null, Guid? id = null) {
        using var data = await db.Multiple($"""
            DECLARE @scope TABLE(id uniqueidentifier PRIMARY KEY);
            INSERT @scope SELECT package_id FROM dbo.Package WHERE (@Name IS NULL OR package_name=@Name) AND (@Id IS NULL OR package_id=@Id);
            SELECT p.*, (SELECT MAX(through_utc) FROM dbo.PendingObservation WHERE package_id=p.package_id) Pending,
                (SELECT through_utc FROM dbo.JobRunState WHERE job_name='DetectBathymetricSurfaceChanges') Baseline
            FROM dbo.Package p JOIN @scope s ON s.id=p.package_id ORDER BY p.package_name;
            SELECT p.*, a.artifact_id ExchangeId,
                COALESCE((SELECT MAX(c.edition) FROM dbo.Candidate c JOIN dbo.CandidateDelivery d ON d.candidate_id=c.candidate_id
                    WHERE c.product_id=p.product_id AND d.mode=2 AND d.state=3 AND d.decision IS NOT NULL),0) LastDistributorEdition
            FROM dbo.Product p JOIN @scope s ON s.id=p.package_id
            LEFT JOIN dbo.CandidateArtifact a ON a.candidate_id=p.current_candidate_id AND a.kind='ExchangeSet'
            ORDER BY p.product_specification;
            {Candidates}
            JOIN dbo.Product p ON c.candidate_id=p.current_candidate_id JOIN @scope s ON s.id=p.package_id;
            {Deliveries}
            JOIN dbo.Product p ON d.candidate_id=p.current_candidate_id JOIN @scope s ON s.id=p.package_id ORDER BY d.reserved_at_utc,d.delivery_id;
            SELECT j.package_id,j.job_id,j.job_type FROM dbo.Job j JOIN @scope s ON s.id=j.package_id WHERE finished_at_utc IS NULL ORDER BY job_id;
            """, new { Name = name, Id = id });
        var packages = (await data.ReadAsync<PackageSnapshot>()).ToDictionary(p => p.PackageId);
        var products = await data.ReadAsync<ProductSnapshot>();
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
        var transfers = (await db.Rows<CandidateDelivery>(Deliveries + " " + """
            JOIN dbo.Candidate c ON d.candidate_id=c.candidate_id WHERE c.product_id=@product ORDER BY reserved_at_utc
            """, new { product })).ToLookup(d => d.CandidateId);
        var candidates = await db.Rows<CandidateData>(Candidates + " WHERE c.product_id=@product ORDER BY source_through_utc,candidate_id", new { product });
        var events = await db.Rows<PackageHistory>("SELECT event_id,package_id,product_id,candidate_id,operation,status,at_utc,actor FROM dbo.PackageHistory WHERE product_id=@product ORDER BY event_id", new { product });
        return new(candidates.Select(c => c.View(transfers[c.CandidateId])).ToArray(), events);
    }

    /// <summary>Retain the exact members and status visible when the event occurred.</summary>
    internal async Task Record(Guid id, string operation, string actor, Guid? member = null) {
        var package = await Load(id);
        foreach (var p in package.Products.Where(p => member == null || p.ProductId == member))
            await db.Exec("""
                INSERT dbo.PackageHistory(package_id,product_id,candidate_id,operation,status,actor)
                VALUES(@id,@ProductId,@CurrentCandidateId,@operation,@status,@actor)
                """, new { id, p.ProductId, p.CurrentCandidateId, operation, status = package.StatusOf(p), actor });
    }

    /// <summary>Retire before replacing, preserving delivery, artifact, source and validation evidence.</summary>
    internal async Task Retire(ProductSnapshot p, CandidateOutcome outcome) {
        if (p.Protected && outcome is CandidateOutcome.Discarded or CandidateOutcome.Superseded) throw new WorkflowConflict();
        if (outcome is CandidateOutcome.Rejected or CandidateOutcome.PackageRejected &&
            p.Transfer is { Decision: null }) throw new WorkflowConflict();
        if (p.Current is { } candidate) {
            WorkflowConflict.Require(await db.Exec("UPDATE dbo.Candidate SET outcome=@outcome WHERE candidate_id=@CandidateId AND outcome IS NULL",
                new { candidate.CandidateId, outcome }) == 1);
        }
        await db.Exec("UPDATE dbo.Product SET current_candidate_id=NULL WHERE product_id=@ProductId", new { p.ProductId });
    }

    internal Task<Guid?> PackageFor(string name) =>
        db.Find<Guid?>("SELECT package_id FROM dbo.Product WHERE dataset_name=@name", new { name });

    private sealed record CandidateData(Guid CandidateId, Guid ProductId, Guid PackageId, Guid? SnapshotId, int BaseEdition, int BaseUpdate,
        int Edition, int Update, DateTimeOffset SourceThroughUtc, LifecycleStatus Status, bool? ValidationPassed, CandidateOutcome? Outcome)
    {
        internal Candidate View(IEnumerable<CandidateDelivery> deliveries) => new(CandidateId, ProductId, PackageId, SnapshotId,
            BaseEdition, BaseUpdate, Edition, Update, SourceThroughUtc, Status, ValidationPassed, Outcome, deliveries.ToArray());
    }
    internal Task<Guid?> FindProductId(string name) =>
        db.Find<Guid?>("SELECT product_id FROM dbo.Product WHERE dataset_name=@name", new { name });

    internal Task SetHold(Guid packageId, bool held) =>
        db.Exec("UPDATE dbo.Package SET held=@held WHERE package_id=@packageId", new { packageId, held });

    internal Task ResetAfterDiscard(Guid packageId) =>
        db.Exec("UPDATE dbo.Package SET export_failed=0,replay_from_utc=NULL WHERE package_id=@packageId", new { packageId });

    internal Task SetExportFailure(Guid packageId, bool failed) =>
        db.Exec("UPDATE dbo.Package SET export_failed=@failed WHERE package_id=@packageId", new { packageId, failed });

    internal Task SetConflict(Guid packageId, bool blocked) =>
        db.Exec("UPDATE dbo.Package SET catalogue_conflict=@blocked WHERE package_id=@packageId", new { packageId, blocked });

    internal Task InsertPackage(Guid packageId, string packageName) =>
        db.Exec("INSERT dbo.Package(package_id,package_name) VALUES(@packageId,@packageName)", new { packageId, packageName });

    /// <summary>Membership changes preserve the permanent product identifier and its historical candidates.</summary>
    internal Task SaveMember(Guid packageId, CatalogueMember member, bool create) {
        var args = new { packageId, member.DatasetName, member.Specification, member.Edition, member.Update };
        if (create) return db.Exec("""
            INSERT dbo.Product(product_id,package_id,dataset_name,product_specification,published_edition,published_update)
            VALUES(NEWID(),@packageId,@DatasetName,@Specification,@Edition,@Update)
            """, args);
        return db.Exec("""
            UPDATE dbo.Product SET package_id=@packageId,published_edition=@Edition,published_update=@Update WHERE dataset_name=@DatasetName
            """, args);
    }

    /// <summary>Install the current pointer in the same transaction as the immutable reservation.</summary>
    internal Task Reserve(Guid candidate, PackageSnapshot package, ProductSnapshot product, Guid? snapshot, int edition, DateTimeOffset through) =>
        db.Exec("""
            INSERT dbo.Candidate(candidate_id,product_id,package_id,snapshot_id,base_edition,base_update,edition,update_number,source_through_utc,status)
            VALUES(@candidate,@ProductId,@PackageId,@snapshot,@PublishedEdition,@PublishedUpdate,@edition,0,@through,@status);
            UPDATE dbo.Product SET current_candidate_id=@candidate WHERE product_id=@ProductId;
            """, new { candidate, product.ProductId, package.PackageId, snapshot, product.PublishedEdition, product.PublishedUpdate,
                edition, through, status = LifecycleStatus.Exporting });

    internal Task SetStatus(Guid id, LifecycleStatus status) =>
        db.Exec("UPDATE dbo.Candidate SET status=@status WHERE candidate_id=@id AND outcome IS NULL", new { id, status });

    internal Task SaveResult(Guid candidate, bool? passed, LifecycleStatus status, BathymetricValidatedEvidence? evidence) =>
        db.Exec("""
            UPDATE dbo.Candidate SET validation_passed=@passed,status=@status,registration_evidence=@registration WHERE candidate_id=@candidate
            """, new { passed, status, candidate, registration = evidence == null ? null : JsonSerializer.Serialize(evidence) });

    internal async Task<BathymetricValidatedEvidence> ReadEvidence(Guid candidateId) {
        var json = await db.One<string>("SELECT registration_evidence FROM dbo.Candidate WHERE candidate_id=@candidateId", new { candidateId });
        return JsonSerializer.Deserialize<BathymetricValidatedEvidence>(json) ?? throw new WorkflowConflict();
    }

    internal Task AdvancePublishedVersion(Candidate candidate) =>
        db.Exec("UPDATE dbo.Product SET published_edition=@Edition,published_update=@Update WHERE current_candidate_id=@CandidateId",
            new { candidate.Edition, candidate.Update, candidate.CandidateId });

    internal Task CompleteRegistration(Guid packageId, DateTimeOffset? replay) =>
        db.Exec("UPDATE dbo.Package SET replay_from_utc=@replay,live_replay_from_utc=NULL,catalogue_conflict=0 WHERE package_id=@packageId", new { replay, packageId });
}
