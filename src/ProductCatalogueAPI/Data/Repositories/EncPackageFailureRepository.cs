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
        JOIN dbo.ProductDelivery d ON d.product_revision_id = r.product_revision_id AND d.product_export_track_id = t.product_export_track_id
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
    public async Task<EncPackageFailureAcknowledgementResult> TryAcknowledgeFailureAsync(string sourceName, Guid[] rejectedDeliveryIds,
        string actor, DateTime nowUtc, CancellationToken cancellationToken = default) {
        if (string.IsNullOrWhiteSpace(sourceName) || sourceName.Length > 64 ||
            rejectedDeliveryIds is not { Length: >= 1 and <= 2 } || rejectedDeliveryIds.Contains(Guid.Empty) ||
            rejectedDeliveryIds.Distinct().Count() != rejectedDeliveryIds.Length)
            return new(EncPackageFailureAcknowledgementStatus.Conflict);
        // Compiler jobs retain the original package identity after the active package is retired.
        // The existing serializable acknowledgement rechecks the exact evidence and source before mutation.
        Guid[] identities;
        using (var connection = _connectionFactory.Create()) {
            identities = (await connection.QueryAsync<Guid>(new CommandDefinition("""
                SELECT j.package_id FROM dbo.ProductDelivery d
                JOIN dbo.Job j ON j.revision_id = d.product_revision_id AND j.job_type = 2
                WHERE d.delivery_id IN @DeliveryIds AND d.status = 'Rejected' AND j.package_id IS NOT NULL
                GROUP BY j.package_id
                HAVING COUNT(DISTINCT d.delivery_id) = @ExpectedCount;
                """, new { DeliveryIds = rejectedDeliveryIds, ExpectedCount = rejectedDeliveryIds.Length }, cancellationToken: cancellationToken))).ToArray();
        }
        return identities is [var packageId]
            ? await TryAcknowledgeFailureAsync(sourceName, packageId, rejectedDeliveryIds, actor, nowUtc, cancellationToken)
            : new(EncPackageFailureAcknowledgementStatus.Conflict);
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
        var tracks = new List<ProductExportTrackRecord>(2);
        foreach (var (name, specification) in new[] { (package.SourceDatasetName, ProductSpecification.S101), (package.S57DatasetName, ProductSpecification.S57) }) {
            if (name is null) continue;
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
        var actionTracks = await ProductRepository.ReadActionTracksAsync(connection, transaction, tracks.Select(t => t.DatasetName).ToArray(), cancellationToken);
        if (!ProductActionService.PackageActions(package, actionTracks.SingleOrDefault(t => t.Id == tracks[0].Id),
            tracks.Count == 2 ? actionTracks.SingleOrDefault(t => t.Id == tracks[1].Id) : null, new(true, false, false)).Contains(ProductCatalogue.Contracts.ProductAction.Acknowledge))
            return new(EncPackageFailureAcknowledgementStatus.Conflict);
        var rejectedTracks = tracks.Where(t => t.State == ProductState.Rejected).ToArray();
        var rejected = (await connection.QueryAsync<RejectedDelivery>(new CommandDefinition(CurrentRejectionsSql,
            new { PackageId = packageId, Rejected = ProductState.Rejected }, transaction, cancellationToken: cancellationToken))).ToDictionary(row => row.TrackId);
        if (rejected.Count != rejectedTracks.Length || !rejected.Values.Select(row => row.DeliveryId).ToHashSet().SetEquals(rejectedDeliveryIds))
            return new(EncPackageFailureAcknowledgementStatus.Conflict);

        var retirePair = rejectedTracks.Length == tracks.Count ||
            tracks.Any(t => t.State == ProductState.ChangesDetected && t.CandidateEdition is null);
        DateTime? retiredThroughUtc = null;
        if (retirePair) {
            // Repairs can give the members different snapshot times. Only edits covered by every
            // retired member may be suppressed; the original acknowledgement time is audit only.
            var boundaries = (await connection.QueryAsync<DateTime>(new CommandDefinition("""
                SELECT CONVERT(datetime2(7), j.scan_through_utc)
                FROM dbo.ProductExportTrack t
                CROSS APPLY (SELECT TOP (1) r.product_revision_id FROM dbo.ProductRevision r
                    WHERE r.product_export_track_id = t.product_export_track_id
                    ORDER BY r.created_at_utc DESC, r.product_revision_id DESC) r
                JOIN dbo.Job j ON j.revision_id = r.product_revision_id AND j.package_id = @PackageId AND j.job_type = 2
                WHERE t.product_export_track_id IN @TrackIds;
                """, new { PackageId = packageId, TrackIds = tracks.Select(t => t.Id).ToArray() }, transaction, cancellationToken: cancellationToken))).ToArray();
            if (boundaries.Length != tracks.Count || boundaries.Any(boundary => boundary == default || boundary > nowUtc))
                return new(EncPackageFailureAcknowledgementStatus.Conflict);
            retiredThroughUtc = DateTime.SpecifyKind(boundaries.Min(), DateTimeKind.Utc);
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.ProductStateHistory (product_state_history_id, product_export_track_id, state,
                    edition_number, update_number, owner, occurred_at_utc, error_code, error_message)
                VALUES (NEWID(), @TrackId, @State, @Edition, @Update, @Actor, @NowUtc, @CutoffCode, @Cutoff);
                """, WithUtcTimes(new { TrackId = tracks[0].Id, State = tracks[0].State,
                    Edition = tracks[0].CandidateEdition ?? tracks[0].PublishedEdition, Update = tracks[0].CandidateUpdate ?? tracks[0].PublishedUpdate,
                    Actor = actor, CutoffCode = EncPackageFailureRules.ReplayCutoffCode,
                    Cutoff = retiredThroughUtc.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture) }, ("NowUtc", nowUtc)), transaction, cancellationToken: cancellationToken));
        }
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
                DECLARE @Retired TABLE (TrackId uniqueidentifier, State int, Edition int, UpdateNumber int);
                UPDATE t SET state = @Idle, updated_at_utc = @NextAtUtc
                OUTPUT inserted.product_export_track_id, inserted.state, inserted.published_edition, inserted.published_update INTO @Retired
                FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
                WHERE t.state = @ChangesDetected AND t.candidate_edition IS NULL
                  AND ((p.dataset_name = @SourceName AND t.product_specification = 'S101')
                    OR (p.dataset_name = @MappedName AND t.product_specification = 'S57'));
                INSERT dbo.ProductStateHistory (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
                SELECT NEWID(), TrackId, State, Edition, UpdateNumber, @Actor, @NextAtUtc FROM @Retired;
                DELETE FROM dbo.EncPackage WHERE package_id = @PackageId AND source_dataset_name = @SourceName;
                """, WithUtcTimes(new { SourceName = sourceName, MappedName = package.S57DatasetName, PackageId = packageId,
                    Idle = ProductState.Idle, ChangesDetected = ProductState.ChangesDetected, Actor = actor }, ("NextAtUtc", nowUtc.AddTicks(1))), transaction, cancellationToken: cancellationToken));
            // Reopen the exclusive snapshot boundary even if DPC has already advanced globally.
            // Upsert retains observed_through_utc and clamps stale in-flight scans to the durable retirement marker.
            await UpsertReplayAsync(connection, transaction, sourceName, retiredThroughUtc!.Value, cancellationToken);
        }
        // Partial retirement leaves the peer and all pending observations untouched. The detector
        // compares the retired member's immutable snapshot rather than the acknowledgement timestamp.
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
