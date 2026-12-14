using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    /// <summary>Finds the compiler reservation by the exact revision selected by the operator.</summary>
    internal async Task<Guid?> FindEncExportAsync(Guid revisionId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        return await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT job_id FROM dbo.Job WHERE job_type = 2 AND revision_id = @RevisionId;
            """, new { RevisionId = revisionId }, cancellationToken: token));
    }

    /// <summary>Pins the validation job to the same revision and the exact stored exchange set.</summary>
    /// <param name="db">Open System database connection.</param>
    /// <param name="tx">Transaction that moved the track to Validating.</param>
    /// <param name="member">Reserved compiler input and candidate identity.</param>
    /// <param name="exchangeSet">Stored artifact ID for the exact candidate.</param>
    /// <param name="now">Database UTC time for queue admission.</param>
    /// <param name="attempts">Validator attempt budget.</param>
    /// <param name="token">Cancels insertion before the caller commits.</param>
    /// <returns>The new validation job ID.</returns>
    private static async Task<Guid> CreateValidationAsync(SqlConnection db, SqlTransaction tx, EncRow member,
        Guid exchangeSet, DateTimeOffset now, int attempts, CancellationToken token) {
        var id = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.Job(job_id, operation_id, job_type, state, created_at_utc, available_at_utc,
                scan_through_utc, attempt, max_attempts, package_id, revision_id, expected_track_version, input_artifact_id, payload)
            SELECT @Id, @Operation, @Type, 0, @Now, @Now, @SourceThroughUtc, 0, @Attempts,
                @PackageId, @RevisionId, row_version, @ExchangeSet, @Payload
            FROM dbo.ProductExportTrack WHERE product_export_track_id = @TrackId;
            """, new { Id = id, Operation = Guid.NewGuid(), Type = (int)ScheduledJobType.ValidateDataset, Now = now,
                member.SourceThroughUtc, Attempts = attempts, member.PackageId, member.RevisionId, ExchangeSet = exchangeSet, member.TrackId,
                Payload = JsonSerializer.Serialize(new { member.PublishedEdition, member.PublishedUpdate, member.SourceDatasetName }) }, tx, cancellationToken: token));
        return id;
    }
}
