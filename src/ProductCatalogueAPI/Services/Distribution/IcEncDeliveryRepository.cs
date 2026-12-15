using System.Data.Common;
using System.Data;
using Dapper;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Operations;
using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Services.Distribution;

public sealed class IcEncDeliveryRepository(DbConnectionFactory connectionFactory)
{
    /// <summary>Reserves the selected revision under the current publication attempt transaction.</summary>
    internal static async Task<PublicationInput?> ReserveScheduledAsync(IDbConnection connection, IDbTransaction transaction,
        string datasetName, ProductSpecification specification, int edition, int update, Guid jobId, DateTime nowUtc,
        CancellationToken cancellationToken, Guid? packageId = null, Guid? revisionId = null, SendToIcEncMode mode = SendToIcEncMode.Live) {
        // A package must still own the exact candidate when the transfer is reserved.
        if (!packageId.HasValue && await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.EncPackage WITH (UPDLOCK, HOLDLOCK)
                WHERE (source_dataset_name = @DatasetName AND @Specification = 'S101') OR
                      (s57_dataset_name = @DatasetName AND @Specification = 'S57')) THEN 1 ELSE 0 END);
            """, new { DatasetName = datasetName, Specification = specification.ToString() }, transaction, cancellationToken: cancellationToken))) return null;
        if (packageId.HasValue && !await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.EncPackage WITH (UPDLOCK, HOLDLOCK)
                WHERE package_id = @PackageId AND s57_discarded = 0 AND s101_discarded = 0
                    AND ((source_dataset_name = @DatasetName AND @Specification = 'S101') OR (s57_dataset_name = @DatasetName AND @Specification = 'S57')))
                THEN 1 ELSE 0 END);
            """, new { PackageId = packageId, DatasetName = datasetName, Specification = specification.ToString() }, transaction, cancellationToken: cancellationToken))) return null;

        var track = await connection.QuerySingleOrDefaultAsync<DeliveryTrack>(new CommandDefinition("""
            SELECT t.product_export_track_id AS Id, t.state AS State, t.candidate_edition AS Edition,
                   t.candidate_update AS [Update]
            FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
            INNER JOIN dbo.Product p ON p.product_id = t.product_id
            WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WHERE h.product_export_track_id = t.product_export_track_id);
            """, new { DatasetName = datasetName, Specification = specification.ToString() }, transaction, cancellationToken: cancellationToken));
        if (track is null || track.State != ProductState.ReadyForDistribution ||
            track.Edition != edition || track.Update != update)
            return null;

        // A recovered absence requires a new operator-requested send, never a replay of the orphaned invocation.
        if (await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.ProductDelivery WITH (UPDLOCK, HOLDLOCK)
            WHERE product_export_track_id = @TrackId AND job_id = @JobId;
            """, new { TrackId = track.Id, JobId = jobId }, transaction, cancellationToken: cancellationToken)) != 0)
            return null;

        // A replaced candidate can have the same version. Only the latest matching revision is eligible.
        var artifact = await connection.QuerySingleOrDefaultAsync<DeliveryArtifact>(new CommandDefinition("""
            SELECT TOP 1 r.product_revision_id AS RevisionId, a.product_artifact_id AS ArtifactId
            FROM dbo.ProductRevision r
            OUTER APPLY (SELECT TOP 1 product_artifact_id FROM dbo.ProductArtifact
                         WHERE product_revision_id = r.product_revision_id AND artifact_kind = 'ExchangeSet'
                         ORDER BY created_at_utc DESC, product_artifact_id DESC) a
            WHERE r.product_export_track_id = @TrackId AND r.edition_number = @Edition
              AND r.update_number = @Update
            ORDER BY r.created_at_utc DESC, r.product_revision_id DESC;
            """, new { TrackId = track.Id, Edition = edition, Update = update }, transaction, cancellationToken: cancellationToken));
        if (revisionId.HasValue && artifact?.RevisionId != revisionId) return null;
        if (artifact is null || artifact.ArtifactId is null)
            throw new InvalidOperationException("The candidate has no stored exchange set.");
        if (specification == ProductSpecification.S102 && !await connection.ExecuteScalarAsync<bool>(new CommandDefinition($$"""
            SELECT CONVERT(bit, CASE WHEN {{ProductRepository.VerifiedBathymetricValidationPredicate("@RevisionId", "@ArtifactId")}} THEN 1 ELSE 0 END);
            """, new { artifact.RevisionId, artifact.ArtifactId }, transaction, cancellationToken: cancellationToken)))
            return null;

        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM dbo.ProductRevision newer
                JOIN dbo.ProductRevision reserved ON reserved.product_revision_id = @RevisionId
                WHERE newer.product_export_track_id = @TrackId AND (newer.created_at_utc > reserved.created_at_utc OR
                    (newer.created_at_utc = reserved.created_at_utc AND newer.product_revision_id > reserved.product_revision_id))) THEN 1 ELSE 0 END);
            """, new { artifact.RevisionId, TrackId = track.Id }, transaction, cancellationToken: cancellationToken))) return null;
        if (await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.ProductDelivery WITH (UPDLOCK, HOLDLOCK)
            WHERE product_revision_id = @RevisionId AND status <> 'NotDelivered';
            """, new { artifact.RevisionId }, transaction, cancellationToken: cancellationToken)) != 0) return null;
        var deliveryId = Guid.NewGuid();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ProductDelivery
                (delivery_id, product_export_track_id, product_revision_id, job_id, status, reserved_at_utc, exchange_set_id)
            VALUES (@DeliveryId, @TrackId, @RevisionId, @JobId, 'Sending', @NowUtc, @ArtifactId);
            UPDATE dbo.ProductExportTrack
            SET state = @State, updated_at_utc = @NowUtc
            WHERE product_export_track_id = @TrackId;
            INSERT INTO dbo.ProductStateHistory
                (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
            VALUES (@HistoryId, @TrackId, @State, @Edition, @Update, @Owner, @NowUtc);
            """, new { DeliveryId = deliveryId, TrackId = track.Id, artifact.RevisionId, JobId = jobId,
                       NowUtc = nowUtc, artifact.ArtifactId, State = ProductState.InTransit, Edition = edition, Update = update,
                       HistoryId = Guid.NewGuid(), Owner = mode == SendToIcEncMode.Simulation ? "Distributor simulation" : "IC-ENC delivery" }, transaction, cancellationToken: cancellationToken));
        return new PublicationInput(deliveryId, datasetName, specification.ToString(), edition, update, artifact.RevisionId) { Mode = mode };
    }

    /// <summary>Reconciles the exact outstanding delivery using its stored revision and the reported intake outcome.</summary>
    /// <param name="deliveryId">The delivery reserved by the publication job.</param>
    /// <param name="jobId">The terminal publication job that owns the delivery.</param>
    /// <param name="received">Whether the distributor received the exchange set.</param>
    /// <param name="evidenceReference">Reference to the verified intake outcome.</param>
    /// <param name="owner">Operator recorded in history.</param>
    /// <param name="token">Cancels reconciliation before commit.</param>
    /// <param name="datasetName">Canonical dataset identity expected to own the delivery.</param>
    /// <param name="specification">Exact workflow specification.</param>
    /// <returns>Whether the exact pending delivery was reconciled.</returns>
    public async Task<bool> ReconcileOrphanedEncAsync(Guid deliveryId, Guid jobId, bool received,
        string evidenceReference, string? owner, CancellationToken token, string datasetName, ProductSpecification specification) {
        if (specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102))
            return false;
        await using var connection = (Microsoft.Data.SqlClient.SqlConnection)connectionFactory.Create();
        await connection.OpenAsync(token);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var affected = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            -- Idempotent replay never modifies the track or its newer candidate.
            IF EXISTS (SELECT 1 FROM dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK)
                JOIN dbo.ProductExportTrack t ON t.product_export_track_id = d.product_export_track_id
                JOIN dbo.Product p ON p.product_id = t.product_id
                JOIN dbo.Job j ON j.job_id = d.job_id
                WHERE d.delivery_id = @DeliveryId AND d.job_id = @JobId AND p.dataset_name = @DatasetName
                    AND t.product_specification = @Specification AND j.finished_at_utc IS NOT NULL AND j.job_type = @JobType
                    AND (d.status = @Status OR (@Status = 'Delivered' AND d.status IN ('Accepted','Rejected')))
                    AND TRY_CONVERT(int, JSON_VALUE(j.payload, '$.Mode')) IN (1, 2)
                    AND (@Status = 'NotDelivered' OR TRY_CONVERT(int, JSON_VALUE(j.payload, '$.Mode')) = 2))
            BEGIN SELECT 1; RETURN; END;

            DECLARE @TrackId uniqueidentifier, @Edition int, @Update int;
            SELECT @TrackId = t.product_export_track_id, @Edition = r.edition_number, @Update = r.update_number
            FROM dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) ON t.product_export_track_id = d.product_export_track_id
            JOIN dbo.Product p ON p.product_id = t.product_id
            JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id AND r.product_export_track_id = t.product_export_track_id
            JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id
            WHERE deliveryJob.finished_at_utc IS NOT NULL AND deliveryJob.job_type = @JobType
                AND TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')) IN (1, 2)
                AND (@Status = 'NotDelivered' OR TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')) = 2)
                AND p.dataset_name = @DatasetName AND d.delivery_id = @DeliveryId AND d.job_id = @JobId
                AND t.product_specification = @Specification
                AND d.status IN ('Sending','Uncertain') AND t.state = @InTransit
                AND t.candidate_edition = r.edition_number AND t.candidate_update = r.update_number
                AND NOT EXISTS (SELECT 1 FROM dbo.ProductRevision newer WHERE newer.product_export_track_id = t.product_export_track_id
                    AND (newer.created_at_utc > r.created_at_utc OR (newer.created_at_utc = r.created_at_utc AND newer.product_revision_id > r.product_revision_id)));
            IF @TrackId IS NULL BEGIN SELECT 0; RETURN; END;

            DECLARE @Now datetime2(7) = SYSUTCDATETIME();
            UPDATE dbo.ProductDelivery SET status = @Status, completed_at_utc = @Now, error_message = NULL WHERE delivery_id = @DeliveryId;
            UPDATE dbo.ProductExportTrack SET state = @TrackState, updated_at_utc = @Now WHERE product_export_track_id = @TrackId;
            INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number,
                owner, occurred_at_utc, error_code, error_message)
            VALUES (NEWID(), @TrackId, @TrackState, @Edition, @Update, @Owner, @Now, 'IC_ENC_ORPHAN_RECONCILED', @Evidence);
            SELECT 1;
            """, new { DatasetName = datasetName, DeliveryId = deliveryId, JobId = jobId, Specification = specification.ToString(), JobType = specification == ProductSpecification.S102 ? ScheduledJobType.PublishBathymetricSurface : ScheduledJobType.PublishDataset, InTransit = ProductState.InTransit,
                Status = received ? "Delivered" : "NotDelivered", TrackState = received ? ProductState.InTransit : ProductState.ReadyForDistribution,
                Owner = owner, Evidence = $"{(received ? "Receipt confirmed" : "Absence confirmed")}. Delivery: {deliveryId}. Evidence: {evidenceReference}." },
            tx, cancellationToken: token));
        if (affected != 1)
            return false;
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    private sealed class DeliveryTrack
    {
        public Guid Id { get; set; }
        public ProductState State { get; set; }
        public int? Edition { get; set; }
        public int? Update { get; set; }
    }

    private sealed class DeliveryArtifact
    {
        public int Edition { get; set; }
        public int Update { get; set; }
        public Guid RevisionId { get; set; }
        public Guid? ArtifactId { get; set; }
    }

}
