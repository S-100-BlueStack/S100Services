using System.Text.Json;
using Dapper;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Operations;
using S100FC.ProductCatalogue;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    /// <summary>Locks the current package and retries only a terminal infrastructure failure on its exact stored artifact.</summary>
    /// <param name="packageId">Current package selected by source name.</param>
    /// <param name="primary">Authoritative S-101 base.</param>
    /// <param name="mapped">Mapped S-57 base when present.</param>
    /// <param name="enqueue">False for the AvailableActions probe.</param>
    /// <param name="token">Cancels admission before commit.</param>
    /// <param name="snapshot">X-Action-Snapshot from the observed candidate. Rejection acknowledgement uses exact delivery IDs instead.</param>
    /// <returns>The failed or newly queued job ID, or null when ineligible.</returns>
    internal async Task<Guid?> RecoverValidationAsync(Guid packageId, ElectronicProductVersion primary, ElectronicProductVersion? mapped, bool enqueue, CancellationToken token, string? snapshot = null) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        var package = await db.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition(EncPackageRepository.SelectHeaderSql +
            " WITH (UPDLOCK,HOLDLOCK) WHERE package_id = @PackageId AND source_dataset_name = @Name;",
            new { PackageId = packageId, Name = primary.DatasetName }, tx, cancellationToken: token));
        if (package is null || !ProductActionService.PackageAllowsPublication(package) ||
            !string.Equals(package.S57DatasetName, mapped?.DatasetName, StringComparison.OrdinalIgnoreCase)) return null;
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, PackageNames(package), token);
        if (snapshot is not null && snapshot != ActionSnapshot.Package(package, tracks)) return null;
        var members = new List<ProductExportTrackRecord>();
        foreach (var version in new[] { primary, mapped }.OfType<ElectronicProductVersion>()) {
            var spec = members.Count == 0 ? ProductSpecification.S101 : ProductSpecification.S57;
            var track = tracks.SingleOrDefault(t => t.ProductSpecification == spec && t.DatasetName.Equals(version.DatasetName, StringComparison.OrdinalIgnoreCase));
            if (track is null || track.IsManuallyFrozen || track.HasActiveWork || track.PublishedEdition != version.Edition ||
                track.PublishedUpdate != (version.Update ?? (version.Edition == 0 ? 0 : null))) return null;
            members.Add(track);
        }
        // Both published bases fence recovery. Only S-101 can own a validation job.
        foreach (var track in members.Where(t => t.ProductSpecification == ProductSpecification.S101)) {
            if (track.State != ProductState.Error || track.HasProtectedDelivery || !track.HasExchangeSet || track.LatestRevisionId is not Guid revision) continue;
            var prior = await db.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition($"""
                SELECT TOP (1) {Columns} FROM dbo.Job j WITH (UPDLOCK,HOLDLOCK)
                WHERE j.package_id = @PackageId AND j.revision_id = @Revision AND j.job_type = 3
                ORDER BY j.created_at_utc DESC, j.job_id DESC;
                """, new { PackageId = packageId, Revision = revision }, tx, cancellationToken: token));
            if (prior is not { State: ScheduledJobState.Failed, LastFailure: { } failure } || prior.Attempt < prior.MaxAttempts ||
                !IsTransient(failure)) continue;
            var member = await ReadEncRowAsync(db, tx, prior.JobId, requireCurrent: false, token);
            if (member?.ExchangeSetId is not Guid artifact || member.PublishedEdition != track.PublishedEdition ||
                member.PublishedUpdate != track.PublishedUpdate || member.Edition != track.CandidateEdition || member.Update != track.CandidateUpdate ||
                await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                    SELECT COUNT(*) FROM dbo.ProductArtifact WHERE product_artifact_id = @Artifact AND product_revision_id = @Revision
                        AND artifact_kind = 'ExchangeSet' AND DATALENGTH(content) > 0;
                    """, new { Artifact = artifact, Revision = revision }, tx, cancellationToken: token)) != 1) continue;
            if (!enqueue) return prior.JobId;
            await SetEncStateAsync(db, tx, member, ProductState.Validating, null, token);
            var id = await CreateValidationAsync(db, tx, member, artifact, await UtcNowAsync(db, tx, token), AttemptBudget, token);
            await tx.CommitAsync(CancellationToken.None);
            return id;
        }
        return null;
    }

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
        if (member.Specification != "S101")
            throw new InvalidOperationException("Only an S-101 exchange set can be queued for validation.");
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
