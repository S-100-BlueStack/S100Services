using System.Data;
using Dapper;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Data.Repositories;

public sealed partial class EncPackageRepository
{
    /// <summary>Distinguishes durable execution from abandoned legacy inline compilers during coexistence.</summary>
    internal async Task<bool> IsScheduledPackageAsync(Guid packageId, CancellationToken token) {
        using var connection = _connectionFactory.Create();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.ScheduledEncMember WHERE package_id = @PackageId;
            """, new { PackageId = packageId }, cancellationToken: token)) != 0;
    }

    private static async Task<bool> ReserveScheduledPairAsync(IDbConnection db, IDbTransaction tx, EncPackage package, EncQueueReservation reservation, CancellationToken token) {
        foreach (var (specification, name, plan) in new[] {
            (ProductSpecification.S101, package.SourceDatasetName, reservation.S101),
            (ProductSpecification.S57, package.S57DatasetName, reservation.S57)
        }) {
            var queued = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                DECLARE @TrackId uniqueidentifier, @ObservedTarget int;
                SELECT @TrackId = t.product_export_track_id,
                       @ObservedTarget = COALESCE(retired.edition, t.published_edition) + 1
                FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
                JOIN dbo.Product p ON p.product_id = t.product_id
                CROSS APPLY (
                    SELECT MAX(v.edition) AS edition
                    FROM (SELECT t.published_edition AS edition UNION ALL
                        SELECT h.edition_number FROM dbo.ProductStateHistory h
                        WHERE h.product_export_track_id = t.product_export_track_id AND h.error_code = 'ENC_PACKAGE_ACKNOWLEDGED') v
                ) retired
                WHERE p.dataset_name = @Name AND t.product_specification = @Specification
                  AND t.published_edition = @PublishedEdition AND t.published_update = @PublishedUpdate
                  AND t.state = @Pending AND t.candidate_edition IS NULL AND t.candidate_update IS NULL
                  AND NOT EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WHERE h.product_export_track_id = t.product_export_track_id);
                IF @TrackId IS NULL OR @ObservedTarget <> @TargetEdition
                BEGIN SELECT 0; RETURN; END;

                DECLARE @Now datetime2(7) = SYSUTCDATETIME();
                DECLARE @Token binary(8);
                UPDATE dbo.ProductExportTrack SET state = @Exporting, candidate_edition = @TargetEdition,
                    candidate_update = 0, updated_at_utc = @Now
                WHERE product_export_track_id = @TrackId;
                SELECT @Token = row_version FROM dbo.ProductExportTrack WHERE product_export_track_id = @TrackId;

                INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number,
                    owner, occurred_at_utc) VALUES (NEWID(), @TrackId, @Exporting, @TargetEdition, 0, 'ENC Scheduler reservation', @Now);
                INSERT dbo.ProductRevision(product_revision_id, product_export_track_id, revision_type, edition_number, update_number,
                    dataset_yaml, change_summary_yaml, created_by, created_at_utc)
                SELECT @RevisionId, @TrackId, 'NewEdition', @TargetEdition, 0, dataset_yaml, summary_yaml, 'ENC Scheduler reservation', @Now
                FROM dbo.EncPackage WHERE package_id = @PackageId;

                INSERT dbo.ScheduledJob(job_id, operation_id, job_type, state, created_at_utc, available_at_utc, scan_through_utc, attempt, max_attempts)
                SELECT @JobId, @OperationId, @ExportJob, 0, TODATETIMEOFFSET(@Now, '+00:00'), TODATETIMEOFFSET(@Now, '+00:00'),
                    TODATETIMEOFFSET(detected_at_utc, '+00:00'), 0, @MaxAttempts FROM dbo.EncPackage WHERE package_id = @PackageId;
                INSERT dbo.ScheduledEncMember(export_job_id, package_id, track_id, revision_id, published_edition, published_update,
                    edition, update_number, workflow_version)
                VALUES (@JobId, @PackageId, @TrackId, @RevisionId, @PublishedEdition, @PublishedUpdate, @TargetEdition, 0, @Token);
                SELECT 1;
                """, new { Name = name, Specification = specification.ToString(), plan.PublishedEdition, plan.PublishedUpdate,
                    plan.TargetEdition, Pending = ProductState.ChangesDetected, Exporting = ProductState.Exporting, PackageId = package.Id,
                    reservation.MaxAttempts, RevisionId = Guid.NewGuid(), JobId = Guid.NewGuid(), OperationId = Guid.NewGuid(),
                    ExportJob = (int)ScheduledJobType.ExportEncMember }, tx, cancellationToken: token));
            if (queued != 1)
                return false;
        }
        return true;
    }
}
