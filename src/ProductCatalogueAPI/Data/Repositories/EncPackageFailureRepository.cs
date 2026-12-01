using Dapper;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Operations;
using System.Data;
using System.Data.Common;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Retires failed paired attempts using existing immutable history; no S-128 publication or delivery evidence is rewritten.</summary>
public sealed partial class EncPackageRepository
{
    private const string CurrentRejectionsSql = """
        SELECT t.product_export_track_id AS TrackId, d.delivery_id AS DeliveryId
        FROM dbo.EncPackage ep
        JOIN dbo.Product p ON p.dataset_name IN (ep.source_dataset_name, ep.s57_dataset_name)
        JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id
            AND ((t.product_specification = 'S101' AND p.dataset_name = ep.source_dataset_name) OR
                 (t.product_specification = 'S57' AND p.dataset_name = ep.s57_dataset_name))
        CROSS APPLY (SELECT TOP (1) r.product_revision_id, r.edition_number, r.update_number
            FROM dbo.ProductRevision r WHERE r.product_export_track_id = t.product_export_track_id
            ORDER BY r.created_at_utc DESC, r.product_revision_id DESC) r
        JOIN dbo.ProductIcEncDelivery d ON d.product_revision_id = r.product_revision_id AND d.product_export_track_id = t.product_export_track_id
        WHERE ep.package_id = @PackageId AND t.state = @Rejected AND d.status = 'Rejected'
          AND t.candidate_edition = r.edition_number AND t.candidate_update = r.update_number;
        """;

    /// <inheritdoc/>
    public async Task<Guid[]> GetCurrentRejectedDeliveryIdsAsync(Guid packageId, CancellationToken token) {
        using var connection = _connectionFactory.Create();
        var rows = await connection.QueryAsync<RejectedDelivery>(new CommandDefinition(CurrentRejectionsSql,
            new { PackageId = packageId, Rejected = ProductState.Rejected }, cancellationToken: token));
        return rows.Select(row => row.DeliveryId).Order().ToArray();
    }

    /// <inheritdoc/>
    public async Task<EncPackageFailureAcknowledgementResult> TryAcknowledgeFailureAsync(string sourceName, Guid packageId, Guid[] rejectedDeliveryIds,
        string actor, DateTime nowUtc, CancellationToken cancellationToken = default) {
        if (string.IsNullOrWhiteSpace(sourceName) || sourceName.Length > 64 || packageId == Guid.Empty ||
            rejectedDeliveryIds is not { Length: >= 1 and <= 2 } || rejectedDeliveryIds.Contains(Guid.Empty) ||
            rejectedDeliveryIds.Distinct().Count() != rejectedDeliveryIds.Length ||
            string.IsNullOrWhiteSpace(actor) || actor.Length > 256 || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("A failed-package acknowledgement requires exact delivery identities, a bounded actor and a UTC cutoff.");
        using var connection = _connectionFactory.Create();
        if (connection is DbConnection db) await db.OpenAsync(cancellationToken); else connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        var package = await connection.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition(
            $"{SelectHeaderSql} WITH (UPDLOCK, HOLDLOCK) WHERE package_id = @PackageId AND source_dataset_name = @SourceName;",
            new { PackageId = packageId, SourceName = sourceName }, transaction, cancellationToken: cancellationToken));
        var receipts = rejectedDeliveryIds.Select(deliveryId => EncPackageFailureRules.Receipt(packageId, sourceName, deliveryId)).ToArray();
        var recordedAt = await connection.ExecuteScalarAsync<DateTime?>(new CommandDefinition("""
            SELECT MAX(occurred_at_utc) FROM dbo.ProductStateHistory
            WHERE error_code = @HistoryCode AND error_message IN @Receipts
            HAVING COUNT(DISTINCT error_message) = @ExpectedCount;
            """, new { EncPackageFailureRules.HistoryCode, Receipts = receipts, ExpectedCount = receipts.Length }, transaction, cancellationToken: cancellationToken));
        if (recordedAt.HasValue) {
            transaction.Commit();
            return new(EncPackageFailureAcknowledgementStatus.AlreadyAcknowledged, DateTime.SpecifyKind(recordedAt.Value, DateTimeKind.Utc));
        }
        if (package is null) return new(EncPackageFailureAcknowledgementStatus.Conflict);
        // Lock policy before tracks, matching Pause and send reservation order.
        await connection.ExecuteScalarAsync<bool?>(new CommandDefinition("""
            SELECT is_paused FROM dbo.EncPackageControl WITH (UPDLOCK, HOLDLOCK) WHERE source_dataset_name = @SourceName;
            """, new { SourceName = sourceName }, transaction, cancellationToken: cancellationToken));
        var tracks = new List<ProductExportTrackRecord>(2);
        foreach (var (name, specification) in new[] { (package.SourceDatasetName, ProductSpecification.S101), (package.S57DatasetName, ProductSpecification.S57) }) {
            var track = await connection.QuerySingleOrDefaultAsync<ProductExportTrackRecord>(new CommandDefinition("""
                SELECT t.product_export_track_id AS Id, p.dataset_name AS DatasetName, t.product_specification AS ProductSpecification,
                    t.state AS State, t.published_edition AS PublishedEdition, t.published_update AS PublishedUpdate,
                    t.candidate_edition AS CandidateEdition, t.candidate_update AS CandidateUpdate,
                    history.error_code AS ErrorCode, history.error_message AS ErrorMessage,
                    CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold WITH (UPDLOCK, HOLDLOCK)
                        WHERE product_export_track_id = t.product_export_track_id) THEN 1 ELSE 0 END) AS IsManuallyFrozen
                FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) JOIN dbo.Product p ON p.product_id = t.product_id
                OUTER APPLY (SELECT TOP (1) error_code, error_message FROM dbo.ProductStateHistory
                    WHERE product_export_track_id = t.product_export_track_id ORDER BY occurred_at_utc DESC, product_state_history_id DESC) history
                WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification;
                """, new { DatasetName = name, Specification = specification.ToString() }, transaction, cancellationToken: cancellationToken));
            if (track is null) return new(EncPackageFailureAcknowledgementStatus.Conflict);
            tracks.Add(track);
        }
        if (!EncPackageFailureRules.CanAcknowledge(package, tracks[0], tracks[1]))
            return new(EncPackageFailureAcknowledgementStatus.Conflict);
        var rejectedTracks = tracks.Where(t => t.State == ProductState.Rejected).ToArray();
        var rejected = (await connection.QueryAsync<RejectedDelivery>(new CommandDefinition(CurrentRejectionsSql,
            new { PackageId = packageId, Rejected = ProductState.Rejected }, transaction, cancellationToken: cancellationToken))).ToDictionary(row => row.TrackId);
        if (rejected.Count != rejectedTracks.Length || !rejected.Values.Select(row => row.DeliveryId).ToHashSet().SetEquals(rejectedDeliveryIds))
            return new(EncPackageFailureAcknowledgementStatus.Conflict);

        var retirePair = rejectedTracks.Length == 2 ||
            tracks.Any(t => t.State == ProductState.ChangesDetected && t.CandidateEdition is null);
        foreach (var track in rejectedTracks) {
            // The other member keeps its revision and can still receive a late provider decision.
            var changed = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT dbo.ProductStateHistory (product_state_history_id, product_export_track_id, state,
                    edition_number, update_number, owner, occurred_at_utc, error_code, error_message)
                VALUES (NEWID(), @TrackId, @Cancelled, @Edition, @Update, @Actor, @NowUtc, @HistoryCode, @Receipt);
                UPDATE dbo.ProductExportTrack SET state = @Next, candidate_edition = NULL, candidate_update = NULL,
                    candidate_previous_state = NULL, updated_at_utc = @NextAtUtc WHERE product_export_track_id = @TrackId;
                INSERT dbo.ProductStateHistory (product_state_history_id, product_export_track_id, state,
                    edition_number, update_number, owner, occurred_at_utc)
                VALUES (NEWID(), @TrackId, @Next, @PublishedEdition, @PublishedUpdate, @Actor, @NextAtUtc);
                SELECT 1;
                """, WithUtcTimes(new { TrackId = track.Id, Cancelled = ProductState.Cancelled,
                    Next = retirePair ? ProductState.Idle : ProductState.ChangesDetected, Edition = track.CandidateEdition,
                    Update = track.CandidateUpdate, track.PublishedEdition, track.PublishedUpdate,
                    Actor = actor, EncPackageFailureRules.HistoryCode, Receipt = EncPackageFailureRules.Receipt(packageId, sourceName, rejected[track.Id].DeliveryId) }, ("NowUtc", nowUtc), ("NextAtUtc", nowUtc.AddTicks(1))),
                transaction, cancellationToken: cancellationToken));
            if (changed != 1)
                return new(EncPackageFailureAcknowledgementStatus.Conflict);
        }
        if (retirePair) {
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE t SET state = @Idle, updated_at_utc = @NowUtc
                FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
                WHERE t.state = @ChangesDetected AND t.candidate_edition IS NULL
                  AND ((p.dataset_name = @SourceName AND t.product_specification = 'S101')
                    OR (p.dataset_name = @MappedName AND t.product_specification = 'S57'));
                DELETE FROM dbo.EncPackageReplay WHERE source_dataset_name = @SourceName;
                UPDATE dbo.EncPackageControl SET is_paused = 0, paused_at_utc = NULL, updated_at_utc = @NowUtc WHERE source_dataset_name = @SourceName;
                DELETE FROM dbo.EncPackage WHERE package_id = @PackageId AND source_dataset_name = @SourceName;
                """, new { SourceName = sourceName, MappedName = package.S57DatasetName, PackageId = packageId, NowUtc = nowUtc, Idle = ProductState.Idle, ChangesDetected = ProductState.ChangesDetected }, transaction, cancellationToken: cancellationToken));
        } else {
            // Start the retained pair's comparison at the acknowledgement, preserving new edits while the other delivery is pending.
            await connection.ExecuteAsync(new CommandDefinition("""
                DELETE FROM dbo.EncPackageReplay WHERE source_dataset_name = @SourceName AND scan_from_utc < @At
                    AND (observed_through_utc IS NULL OR observed_through_utc <= @At);
                """, WithUtcTimes(new { PackageId = packageId, SourceName = sourceName }, ("At", nowUtc)), transaction,
                cancellationToken: cancellationToken));
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return new(EncPackageFailureAcknowledgementStatus.Acknowledged, nowUtc);
    }

    /// <summary>Preserves datetime2(7) cutoff and history ordering precision instead of relying on provider datetime inference.</summary>
    /// <param name="values">Other command parameters.</param>
    /// <param name="timestamps">Named UTC values compared with persisted source cutoffs.</param>
    /// <returns>Parameters with explicit datetime2 bindings for stable receipts and exact replay comparisons.</returns>
    private static DynamicParameters WithUtcTimes(object values, params (string Name, DateTime? Value)[] timestamps) {
        var parameters = new DynamicParameters(values);
        foreach (var (name, value) in timestamps) parameters.Add(name, value, DbType.DateTime2);
        return parameters;
    }

    private sealed record RejectedDelivery(Guid TrackId, Guid DeliveryId);
}
