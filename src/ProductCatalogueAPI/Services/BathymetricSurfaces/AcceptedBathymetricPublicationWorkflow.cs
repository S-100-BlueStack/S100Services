using System.Data;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.BathymetricSurfaces;

/// <summary>Owns standalone accepted-candidate application and exceptional recovery; S-128 writes remain in Scheduler.</summary>
public sealed class AcceptedBathymetricPublicationWorkflow(DbConnectionFactory connections, ScheduledJobRepository jobs, IS128Catalogue catalogue,
    IOptionsMonitor<SendToIcEncOptions> options)
{
    private const ScheduledJobType ApplyType = ScheduledJobType.ApplyAcceptedDataset;

    /// <summary>Queues the exact verified S-102 application in the transaction recording acceptance.</summary>
    internal static async Task<Guid?> QueueAcceptedAsync(SqlConnection db, SqlTransaction tx, ScheduledJobRepository jobs, string name, Guid revisionId,
        Guid deliveryId, CancellationToken token) {
        var plan = await ReadCurrentAsync(db, tx, name, token);
        if (plan is null || plan.RevisionId != revisionId || plan.DeliveryId != deliveryId)
            return null; // Legacy acceptance without verified metadata is preserved, not silently finalized.
        var previous = await LatestApplicationAsync(db, tx, plan.RevisionId, token);
        return previous?.JobId ?? await jobs.EnqueueWorkflowAsync(db, tx, ApplyType, WorkKey(plan), plan, token, revisionId: plan.RevisionId);
    }

    /// <summary>Checks recovery eligibility using the same transactional rule as the operator mutation.</summary>
    internal Task<Guid?> RetryAsync(string name, bool enqueue, CancellationToken token) => RecoverAsync(name, enqueue, token);

    private async Task<Guid?> RecoverAsync(string name, bool enqueue, CancellationToken token) {
        if (!catalogue.IsAvailable) return null;
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, [name], token);
        var track = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S102 && t.DatasetName.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (track is not { State: ProductState.AcceptedForDistribution, HasActiveWork: false, IsManuallyFrozen: false }) return null;
        var plan = await ReadCurrentAsync(db, tx, name, token);
        if (plan is null || !ModePermits(plan.Mode)) return null;
        var previous = await LatestApplicationAsync(db, tx, plan.RevisionId, token);
        if (previous is not null && !previous.CanRetry) return null;
        if (!enqueue) return previous?.JobId ?? plan.RevisionId;
        var id = await jobs.EnqueueWorkflowAsync(db, tx, ApplyType, WorkKey(plan), plan, token, revisionId: plan.RevisionId);
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    /// <summary>Revalidates the accepted candidate and mode before permitting a leased authoritative write.</summary>
    internal async Task<bool> IsCurrentAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        await jobs.UseWorkflowAsync<AcceptedBathymetricPublication>(id, lease, sid, ApplyType,
            (db, tx, payload) => ReadLeasedPlanAsync(db, tx, id, payload, token), token) is not null;

    /// <summary>Streams an immutable application bundle containing the exact accepted plan and artifacts.</summary>
    internal async Task<Stream?> PrepareAsync(Guid id, JobLease lease, string sid, CancellationToken token) {
        var bundle = await jobs.UseWorkflowAsync<ApplicationBundle>(id, lease, sid, ApplyType, async (db, tx, payload) => {
            var plan = await ReadLeasedPlanAsync(db, tx, id, payload, token);
            if (plan is null) return null;
            var artifacts = (await db.QueryAsync<ArtifactRow>(new CommandDefinition("""
                SELECT a.artifact_kind AS Kind, a.content AS Content FROM dbo.ProductArtifact a
                JOIN dbo.ProductDelivery d ON d.product_revision_id = a.product_revision_id AND d.delivery_id = @DeliveryId
                WHERE a.product_revision_id = @RevisionId AND ((a.product_artifact_id = d.exchange_set_id AND a.artifact_kind = 'ExchangeSet'
                    AND DATALENGTH(a.content) BETWEEN 1 AND 268435456) OR (a.artifact_kind = 'ValidationReport' AND DATALENGTH(a.content) BETWEEN 1 AND 33554432));
                """, new { plan.RevisionId, plan.DeliveryId }, tx, cancellationToken: token))).ToArray();
            var exchange = artifacts.SingleOrDefault(a => a.Kind == "ExchangeSet")?.Content;
            var report = artifacts.SingleOrDefault(a => a.Kind == "ValidationReport")?.Content;
            if (exchange is null || report is null || Convert.ToHexString(SHA256.HashData(exchange)) != plan.Evidence.ExchangeSha256 ||
                Convert.ToHexString(SHA256.HashData(report)) != plan.Evidence.ReportSha256) return null;
            return new ApplicationBundle(plan, exchange, report);
        }, token);
        if (bundle is null) return null;
        var path = Path.Combine(Path.GetTempPath(), $"catalogue-bathy-apply-{Guid.NewGuid():N}.zip");
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true)) {
                await using (var metadata = zip.CreateEntry("bathymetric-plan.json").Open())
                    await JsonSerializer.SerializeAsync(metadata, bundle.Plan, cancellationToken: token);
                await using (var exchange = zip.CreateEntry("exchange.zip", CompressionLevel.NoCompression).Open())
                    await exchange.WriteAsync(bundle.Exchange, token);
                await using (var report = zip.CreateEntry("validation.vld", CompressionLevel.NoCompression).Open())
                    await report.WriteAsync(bundle.Report, token);
            }
            output.Position = 0;
            return output;
        }
        catch {
            await output.DisposeAsync();
            throw;
        }
    }

    /// <summary>Finalizes SQL only after an independent read confirms the exact authoritative application marker.</summary>
    internal Task<JobReceipt?> CompleteAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, ApplyType, async (db, tx, payload) => {
            var plan = await ReadLeasedPlanAsync(db, tx, id, payload, token);
            if (plan is null || !await catalogue.HasBathymetricRegistrationAsync(Identity(plan), token)) return false;
            // Refresh the API catalogue cache before committing so the next detector cycle sees the new edition.
            var version = await catalogue.ReadFreshElectronicProductVersionAsync(plan.DatasetName, "S102", token);
            if (version?.Edition != plan.Edition || version.Update != 0) return false;
            var count = await db.ExecuteAsync(new CommandDefinition("""
                UPDATE t SET state = @Idle, published_edition = @Edition, published_update = 0,
                    candidate_edition = NULL, candidate_update = NULL, candidate_previous_state = NULL, updated_at_utc = SYSUTCDATETIME()
                FROM dbo.ProductExportTrack t JOIN dbo.ProductRevision r ON r.product_export_track_id = t.product_export_track_id
                JOIN dbo.ProductDelivery d ON d.product_revision_id = r.product_revision_id AND d.product_export_track_id = t.product_export_track_id
                WHERE r.product_revision_id = @RevisionId AND d.delivery_id = @DeliveryId AND d.status = 'Accepted'
                  AND t.product_specification = 'S102' AND t.state = @Accepted AND t.candidate_edition = @Edition AND t.candidate_update = 0
                  AND t.published_edition = @PublishedEdition AND t.published_update = 0;
                """, new { plan.RevisionId, plan.DeliveryId, plan.PublishedEdition, plan.Edition, Idle = ProductState.Idle,
                    Accepted = ProductState.AcceptedForDistribution }, tx, cancellationToken: token));
            if (count != 1) return false;
            await db.ExecuteAsync(new CommandDefinition("""
                DECLARE @Now datetime2(7) = SYSUTCDATETIME();
                INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
                SELECT NEWID(), product_export_track_id, @Published, @Edition, 0, 'S-102 registration', @Now FROM dbo.ProductRevision WHERE product_revision_id = @RevisionId;
                INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
                SELECT NEWID(), product_export_track_id, @Idle, @Edition, 0, 'S-102 registration finalization', DATEADD(microsecond, 1, @Now) FROM dbo.ProductRevision WHERE product_revision_id = @RevisionId;
                """, new { plan.RevisionId, plan.Edition, Published = ProductState.Published, Idle = ProductState.Idle }, tx, cancellationToken: token));
            if (!plan.Manual)
                await db.ExecuteAsync(new CommandDefinition("""
                    DELETE dbo.JobRunState WHERE job_name = @Key AND last_successful_run_utc <= CONVERT(datetime2(7), @Through, 127);
                    """, new { Key = ScheduledBathymetricWorkflow.PendingPrefix + plan.DatasetName, Through = plan.ThroughUtc.UtcDateTime.ToString("O") },
                    tx, cancellationToken: token));
            return true;
        }, token);

    private async Task<AcceptedBathymetricPublication?> ReadLeasedPlanAsync(SqlConnection db, SqlTransaction tx, Guid id, string? payload, CancellationToken token) {
        if (payload is null || JsonSerializer.Deserialize<AcceptedBathymetricPublication>(payload) is not { } expected ||
            string.IsNullOrWhiteSpace(expected.DatasetName) || expected.Evidence is null || !ModePermits(expected.Mode)) return null;
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, [expected.DatasetName], token, id);
        if (tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S102) is not
            { State: ProductState.AcceptedForDistribution, HasActiveWork: false, IsManuallyFrozen: false }) return null;
        var current = await ReadCurrentAsync(db, tx, expected.DatasetName, token);
        return current == expected ? current : null;
    }

    /// <summary>Reconstructs the exact current acceptance from durable evidence; never infers success from an edition number.</summary>
    private static async Task<AcceptedBathymetricPublication?> ReadCurrentAsync(SqlConnection db, SqlTransaction tx, string name, CancellationToken token) {
        var rows = (await db.QueryAsync<AcceptedRow>(new CommandDefinition($$"""
            SELECT p.dataset_name AS DatasetName, r.product_revision_id AS RevisionId, d.delivery_id AS DeliveryId,
                   t.published_edition AS PublishedEdition, r.edition_number AS Edition,
                   TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')) AS Mode,
                   producer.payload AS Payload, CONVERT(varchar(64), a.sha256, 2) AS ExchangeHash,
                   CONVERT(varchar(64), report.sha256, 2) AS ReportHash
            FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.Product p ON p.product_id = t.product_id
            CROSS APPLY (SELECT TOP 1 r0.* FROM dbo.ProductRevision r0 WITH (UPDLOCK, HOLDLOCK)
                WHERE r0.product_export_track_id = t.product_export_track_id ORDER BY r0.created_at_utc DESC, r0.product_revision_id DESC) r
            JOIN dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK) ON d.product_revision_id = r.product_revision_id AND d.product_export_track_id = t.product_export_track_id
            JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id
            JOIN dbo.Job producer ON producer.revision_id = r.product_revision_id AND producer.job_type = 11 AND producer.state = 2
            JOIN dbo.ProductArtifact a ON a.product_artifact_id = d.exchange_set_id AND a.product_revision_id = r.product_revision_id AND a.artifact_kind = 'ExchangeSet'
            JOIN dbo.ProductArtifact report ON report.product_revision_id = r.product_revision_id AND report.artifact_kind = 'ValidationReport'
            WHERE p.dataset_name = @Name AND t.product_specification = 'S102' AND t.state = @Accepted
              AND d.status = 'Accepted' AND r.edition_number = t.candidate_edition AND r.update_number = t.candidate_update
              AND t.published_update = 0 AND r.update_number = 0 AND r.edition_number > t.published_edition
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WHERE h.product_export_track_id = t.product_export_track_id)
              AND {{ProductRepository.VerifiedBathymetricValidationPredicate("r.product_revision_id")}};
            """, new { Name = name, Accepted = ProductState.AcceptedForDistribution }, tx, cancellationToken: token))).ToArray();
        if (rows is not [var row] || row.Mode is not (SendToIcEncMode.Live or SendToIcEncMode.Simulation) ||
            JsonSerializer.Deserialize<ScheduledBathymetricWorkflow.ExportWork>(row.Payload) is not { Plan: { } source, Registration: { } evidence } work ||
            !string.Equals(source.DatasetName, row.DatasetName, StringComparison.OrdinalIgnoreCase) || source.PublishedEdition != row.PublishedEdition ||
            evidence.Metadata is null || source.Edition != row.Edition || source.ThroughUtc != work.ThroughUtc || evidence.ExchangeSha256 != row.ExchangeHash || evidence.ReportSha256 != row.ReportHash)
            return null;
        var plan = new AcceptedBathymetricPublication(row.DatasetName, row.RevisionId, row.DeliveryId, row.PublishedEdition, row.Edition,
            source.ThroughUtc, row.Mode, evidence, work.Manual);
        return Identity(plan).IsValid() ? plan : null;
    }

    private static Task<ApplicationRow?> LatestApplicationAsync(SqlConnection db, SqlTransaction tx, Guid revisionId, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<ApplicationRow>(new CommandDefinition("""
            SELECT TOP 1 job_id AS JobId, CONVERT(bit, CASE WHEN state IN (3,4,5) AND finished_at_utc IS NOT NULL
                AND (last_failure IS NULL OR last_failure <> @Expired OR DATEADD(second,30,finished_at_utc) <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
                THEN 1 ELSE 0 END) AS CanRetry FROM dbo.Job WITH (UPDLOCK, HOLDLOCK)
            WHERE job_type = @Type AND package_id IS NULL AND revision_id = @RevisionId ORDER BY created_at_utc DESC, job_id DESC;
            """, new { Type = ApplyType, RevisionId = revisionId, Expired = JobFailureCode.LeaseExpired }, tx, cancellationToken: token));

    private bool ModePermits(SendToIcEncMode mode) => (mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation) &&
        (mode == SendToIcEncMode.Simulation) == (options.Get(SendToIcEncOptions.BathymetricSectionName).Mode == SendToIcEncMode.Simulation);

    private static string WorkKey(AcceptedBathymetricPublication plan) => "S102/" + plan.RevisionId.ToString("D");

    private static BathymetricRegistrationIdentity Identity(AcceptedBathymetricPublication plan) => new(plan.RevisionId, plan.DeliveryId,
        plan.DatasetName, plan.PublishedEdition, plan.Edition, plan.ThroughUtc, (int)plan.Mode, plan.Evidence.Metadata.IssueDate,
        plan.Evidence.Metadata.NotForNavigation, plan.Evidence.ExchangeSha256, plan.Evidence.ReportSha256);

    private sealed record ApplicationBundle(AcceptedBathymetricPublication Plan, byte[] Exchange, byte[] Report);
    private sealed class AcceptedRow
    {
        public string DatasetName { get; set; } = "";
        public Guid RevisionId { get; set; }
        public Guid DeliveryId { get; set; }
        public int PublishedEdition { get; set; }
        public int Edition { get; set; }
        public SendToIcEncMode Mode { get; set; }
        public string Payload { get; set; } = "";
        public string ExchangeHash { get; set; } = "";
        public string ReportHash { get; set; } = "";
    }
    private sealed class ApplicationRow
    {
        public Guid JobId { get; set; }
        public bool CanRetry { get; set; }
    }
    private sealed class ArtifactRow
    {
        public string Kind { get; set; } = "";
        public byte[] Content { get; set; } = [];
    }
}
