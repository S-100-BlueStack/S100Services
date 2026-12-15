using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;

namespace ProductCatalogueAPI.Services.Operations;

/// <summary>Retires unsent candidates without changing authoritative datasets or delivery evidence.</summary>
public sealed class CandidateDiscard(DbConnectionFactory connections, IProductWorkflowRepository workflows, IEncPackageRepository packages, TimeProvider clock)
{
    internal async Task<bool> DiscardPackageAsync(Guid package, string actor, CancellationToken token, string snapshot) =>
        (await packages.TryDiscardPackageAsync(package, actor, clock.GetUtcNow().UtcDateTime, token, snapshot)).Status == EncPackageDiscardStatus.Discarded;

    internal async Task<bool> DiscardMemberAsync(string name, ProductSpecification specification, string actor, CancellationToken token, string snapshot, string? peerName) {
        var track = await workflows.GetTrackAsync(name, specification, token);
        if (track is null || await workflows.GetLatestRevisionIdAsync(track.Id, token) is not Guid revisionId)
            return false;
        var trackId = track.Id;
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var exactStandalone = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.Product p ON p.product_id = t.product_id
            CROSS APPLY (SELECT TOP (1) r.product_revision_id FROM dbo.ProductRevision r WITH (UPDLOCK, HOLDLOCK)
                WHERE r.product_export_track_id = t.product_export_track_id
                ORDER BY r.created_at_utc DESC, r.product_revision_id DESC) r
            WHERE t.product_export_track_id = @TrackId AND r.product_revision_id = @RevisionId
            AND NOT EXISTS (SELECT 1 FROM dbo.EncPackage ep WITH (UPDLOCK, HOLDLOCK)
                WHERE (ep.source_dataset_name = p.dataset_name AND t.product_specification = 'S101')
                OR (ep.s57_dataset_name = p.dataset_name AND t.product_specification = 'S57'));
            """, new { TrackId = trackId, RevisionId = revisionId }, tx, cancellationToken: token));
        if (exactStandalone != 1)
            return false;
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, peerName is null ? [name] : [name, peerName], token);
        var peerSpec = specification == ProductSpecification.S101 ? ProductSpecification.S57 : ProductSpecification.S101;
        var peer = tracks.SingleOrDefault(t => t.ProductSpecification == peerSpec && string.Equals(t.DatasetName, peerName, StringComparison.OrdinalIgnoreCase));
        if (ProductActionService.PeerBlocked(peer)) return false;
        var current = tracks.SingleOrDefault(t => t.Id == trackId);
        if (snapshot != ActionSnapshot.Dataset(revisionId) || current is null || current.LatestRevisionId != revisionId || !ProductActionService.CanDiscardMember(current))
            return false;
        try {
            await ProductRepository.DiscardCandidateAsync(db, tx, trackId, actor, clock.GetUtcNow().UtcDateTime, token);
        }
        catch (InvalidOperationException) {
            return false;
        }
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }
}
