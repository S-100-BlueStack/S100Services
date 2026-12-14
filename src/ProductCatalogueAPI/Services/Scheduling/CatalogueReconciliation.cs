using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks cached differences independently of detector activity. Never holds SQL locks while reading ArcGIS.</summary>
internal sealed class CatalogueReconciliation(IServiceScopeFactory scopes, ILogger<CatalogueReconciliation> logger) : BackgroundService
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        do {
            try {
                await using var scope = scopes.CreateAsyncScope();
                var catalogue = scope.ServiceProvider.GetRequiredService<IS128Catalogue>();
                if (catalogue.IsAvailable)
                    await scope.ServiceProvider.GetRequiredService<ScheduledJobRepository>().ReconcileVersionsAsync(catalogue, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) {
                logger.LogWarning("S-128 reconciliation deferred. Failure {FailureType}.", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed partial class ScheduledJobRepository
{
    /// <summary>Uses the shared cache for discovery and one fresh surface snapshot for a batch of changes.</summary>
    /// <param name="catalogue">Read-only authoritative catalogue.</param>
    /// <param name="token">Cancels discovery or the current SQL transaction.</param>
    internal async Task ReconcileVersionsAsync(IS128Catalogue catalogue, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        var rows = await db.QueryAsync<ProductExportTrackRecord>(new CommandDefinition("""
            SELECT t.product_export_track_id AS Id, p.dataset_name AS DatasetName, t.product_specification AS ProductSpecification,
                   t.state AS State, t.published_edition AS PublishedEdition, t.published_update AS PublishedUpdate,
                   t.candidate_edition AS CandidateEdition, t.candidate_update AS CandidateUpdate, t.candidate_previous_state AS CandidatePreviousState
            FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
            WHERE t.product_specification IN ('S101','S57','S102');
            """, cancellationToken: token));
        S128CatalogueSnapshot? fresh = null;
        foreach (var row in rows) {
            var spec = row.ProductSpecification.ToString();
            var observed = await catalogue.ReadElectronicProductVersionAsync(row.DatasetName, spec, token);
            if (!TryVersion(row, observed, out var version)) {
                logger.LogWarning("Cannot reconcile {DatasetName} {Specification}. S-128 has no valid authoritative version.", row.DatasetName, spec);
                continue;
            }
            if (version == (row.PublishedEdition, row.PublishedUpdate)) continue;
            if (CanReconcile(row) && version.CompareTo((row.PublishedEdition, row.PublishedUpdate)) > 0) {
                if (catalogue is S128SurfaceCatalogue surface) fresh ??= await surface.RefreshAsync(token);
                var confirmed = fresh is null ? await catalogue.ReadFreshElectronicProductVersionAsync(row.DatasetName, spec, token)
                    : fresh.Version(row.DatasetName, spec);
                if (!TryVersion(row, confirmed, out version) || version == (row.PublishedEdition, row.PublishedUpdate)) continue;
                if (version.CompareTo((row.PublishedEdition, row.PublishedUpdate)) > 0 &&
                    await AdvanceBaseAsync(row, version.Edition, version.Update, token)) continue;
            }
            logger.LogWarning("S-128 version conflict for {DatasetName} {Specification}. SQL {Edition}/{Update}, catalogue {ObservedEdition}/{ObservedUpdate}, state {State}. Retained operational base.",
                row.DatasetName, spec, row.PublishedEdition, row.PublishedUpdate, version.Edition, version.Update, row.State);
        }
    }

    /// <summary>Rejects missing, malformed or non-base bathymetric versions.</summary>
    private static bool TryVersion(ProductExportTrackRecord row, ElectronicProductVersion? value, out (int Edition, int Update) version) {
        version = (value?.Edition ?? -1, value?.Update ?? (value?.Edition == 0 ? 0 : -1));
        return row.DatasetName.Equals(value?.DatasetName, StringComparison.OrdinalIgnoreCase) &&
            version.Edition is >= 0 and < int.MaxValue && version.Update is >= 0 and <= 999 &&
            (version.Edition > 0 && row.ProductSpecification != ProductSpecification.S102 || version.Update == 0);
    }

    /// <summary>Never rebase reserved, held, in-flight or accepted work.</summary>
    internal static bool CanReconcile(ProductExportTrackRecord track) =>
        track.State is ProductState.Idle or ProductState.ChangesDetected or ProductState.Error or ProductState.Published or ProductState.Cancelled &&
        track.CandidateEdition is null && track.CandidateUpdate is null &&
        (track.CandidatePreviousState is null || track.State == ProductState.ChangesDetected) &&
        !track.HasProtectedDelivery && !track.HasAcceptedEvidence && !track.HasDeliveredEvidence && !track.HasActiveWork && !track.IsManuallyFrozen;

    /// <summary>Revalidates the old SQL base and outstanding deliveries under the same locks used by operator admission.</summary>
    private async Task<bool> AdvanceBaseAsync(ProductExportTrackRecord row, int edition, int update, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        var track = (await ProductRepository.ReadActionTracksAsync(db, tx, [row.DatasetName], token)).SingleOrDefault(t => t.Id == row.Id);
        if (track is null || !CanReconcile(track) || track.PublishedEdition != row.PublishedEdition || track.PublishedUpdate != row.PublishedUpdate)
            return false;
        // A historical acceptance is safe only when its exact application has succeeded.
        var changed = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            DECLARE @Now datetime2(7) = SYSUTCDATETIME();
            UPDATE dbo.ProductExportTrack SET published_edition = @Edition, published_update = @Update, updated_at_utc = @Now
            WHERE product_export_track_id = @Id AND NOT EXISTS (
                SELECT 1 FROM dbo.ProductDelivery d WITH (UPDLOCK,HOLDLOCK)
                WHERE d.product_export_track_id = @Id AND (d.status IN ('Sending','Uncertain','Delivered')
                  OR (d.status = 'Accepted' AND NOT EXISTS (
                    SELECT 1 FROM dbo.Job a WHERE a.job_type = 6 AND a.state = 2 AND
                        (a.revision_id = d.product_revision_id OR a.related_revision_id = d.product_revision_id)))));
            IF @@ROWCOUNT = 0 BEGIN SELECT 0; RETURN; END;
            INSERT dbo.ProductStateHistory(product_state_history_id,product_export_track_id,state,edition_number,update_number,
                owner,occurred_at_utc,error_code,error_message)
            VALUES (NEWID(),@Id,@State,@Edition,@Update,'S-128 reconciliation',@Now,'S128_BASE_RECONCILED',
                CONCAT('Published base changed from ',@PublishedEdition,'/',@PublishedUpdate,' to ',@Edition,'/',@Update));
            SELECT 1;
            """, new { row.Id, track.State, row.PublishedEdition, row.PublishedUpdate, Edition = edition, Update = update }, tx, cancellationToken: token));
        if (changed != 1) return false;
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }
}
