using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    /// <summary>Queues a new validation of the current immutable revision and its stored exchange set.</summary>
    internal async Task<Guid?> QueueValidationAsync(Guid exportJobId, string datasetName, Guid revisionId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var export = await LockJobAsync(db, tx, exportJobId, token);
        var member = await ReadEncRowAsync(db, tx, exportJobId, requireCurrent: false, token);
        if (export?.State != ScheduledJobState.Succeeded || member is null || member.Specification != "S101" ||
            member.RevisionId != revisionId || !string.Equals(member.DatasetName, datasetName, StringComparison.OrdinalIgnoreCase))
            return null;

        var artifact = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT a.product_artifact_id FROM dbo.ProductArtifact a
            JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) ON t.product_export_track_id = a.product_export_track_id
            JOIN dbo.EncPackage p WITH (UPDLOCK, HOLDLOCK) ON p.package_id = @PackageId AND p.s101_discarded = 0
            LEFT JOIN dbo.EncPackageControl c WITH (UPDLOCK, HOLDLOCK) ON c.source_dataset_name = p.source_dataset_name
            WHERE a.product_revision_id = @RevisionId AND a.artifact_kind = 'ExchangeSet' AND ISNULL(c.is_paused, 0) = 0
              AND t.state IN @Eligible AND t.candidate_edition = @Edition AND t.candidate_update = @Update
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WITH (UPDLOCK, HOLDLOCK) WHERE h.product_export_track_id = t.product_export_track_id)
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductIcEncDelivery d WITH (UPDLOCK, HOLDLOCK)
                  WHERE d.product_revision_id = @RevisionId AND d.status <> 'NotDelivered')
              AND @RevisionId = (SELECT TOP (1) r.product_revision_id FROM dbo.ProductRevision r WITH (UPDLOCK, HOLDLOCK)
                  WHERE r.product_export_track_id = t.product_export_track_id ORDER BY r.created_at_utc DESC, r.product_revision_id DESC);
            """, new { member.PackageId, member.RevisionId, member.Edition, member.Update,
                Eligible = new[] { (int)ProductState.ReadyForDistribution, (int)ProductState.Error } }, tx, cancellationToken: token));
        if (artifact is null)
            return null;
        var now = await UtcNowAsync(db, tx, token);
        await SetEncStateAsync(db, tx, member, ProductState.Validating, null, token);
        var id = await CreateValidationAsync(db, tx, exportJobId, member, artifact.Value, now, options.Value.MaxAttempts, token);
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    /// <summary>Finds the compiler reservation by the exact revision selected by the operator.</summary>
    internal async Task<Guid?> FindEncExportAsync(Guid revisionId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        return await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT export_job_id FROM dbo.ScheduledEncMember WHERE revision_id = @RevisionId;
            """, new { RevisionId = revisionId }, cancellationToken: token));
    }

    private static async Task<Guid> CreateValidationAsync(SqlConnection db, SqlTransaction tx, Guid exportJobId, EncRow member,
        Guid exchangeSet, DateTimeOffset now, int attempts, CancellationToken token) {
        var id = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ScheduledJob(job_id, operation_id, job_type, state, created_at_utc, available_at_utc, scan_through_utc, attempt, max_attempts)
            VALUES (@Id, @Operation, @Type, 0, @Now, @Now, @SourceThroughUtc, 0, @Attempts);
            INSERT dbo.ScheduledEncValidation (validation_job_id, export_job_id, workflow_version, exchange_set_id)
            SELECT @Id, @ExportJob, row_version, @ExchangeSet FROM dbo.ProductExportTrack WHERE product_export_track_id = @TrackId;
            """, new { Id = id, Operation = Guid.NewGuid(), Type = (int)ScheduledJobType.ValidateEncMember, Now = now,
                member.SourceThroughUtc, Attempts = attempts, ExportJob = exportJobId, ExchangeSet = exchangeSet, member.TrackId }, tx, cancellationToken: token));
        return id;
    }
}
