using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Operations;

/// <summary>Controls delivery for the exact active ENC snapshot using the shared System database.</summary>
public sealed class EncPackageControls(DbConnectionFactory connections)
{
    /// <summary>Finds the rejection evidence for the latest candidate on each exact package member.</summary>
    internal async Task<Guid[]> ReadRejectedDeliveriesAsync(Guid packageId, CancellationToken token) {
        using var db = connections.Create();
        var rows = await db.QueryAsync<Guid>(new CommandDefinition("""
            SELECT d.delivery_id
            FROM dbo.EncPackage ep
            JOIN dbo.Product p ON p.dataset_name IN (ep.source_dataset_name, ep.s57_dataset_name)
            JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id
                AND ((p.dataset_name = ep.source_dataset_name AND t.product_specification = 'S101')
                  OR (p.dataset_name = ep.s57_dataset_name AND t.product_specification = 'S57'))
            CROSS APPLY (SELECT TOP 1 product_revision_id FROM dbo.ProductRevision r0
                WHERE r0.product_export_track_id = t.product_export_track_id
                ORDER BY r0.created_at_utc DESC, r0.product_revision_id DESC) r
            JOIN dbo.ProductDelivery d ON d.product_revision_id = r.product_revision_id AND d.status = 'Rejected'
            WHERE ep.package_id = @PackageId AND t.state = @Rejected;
            """, new { PackageId = packageId, Rejected = ProductState.Rejected }, cancellationToken: token));
        return rows.ToArray();
    }

    /// <summary>Updates a pre-send package only when both the selected snapshot and its observed control version still match.</summary>
    internal async Task<long?> SetPausedAsync(string source, Guid packageId, long version, bool paused, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var current = await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            SELECT control_version FROM dbo.EncPackage WITH (UPDLOCK, HOLDLOCK)
            WHERE package_id = @PackageId AND source_dataset_name = @Source AND s57_dataset_name IS NOT NULL
              AND s57_discarded = 0 AND s101_discarded = 0;
            """, new { PackageId = packageId, Source = source }, tx, cancellationToken: token));
        if (current != version)
            return null;
        var count = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.EncPackage ep
            JOIN dbo.Product p ON p.dataset_name IN (ep.source_dataset_name, ep.s57_dataset_name)
            JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) ON t.product_id = p.product_id
                AND ((p.dataset_name = ep.source_dataset_name AND t.product_specification = 'S101')
                  OR (p.dataset_name = ep.s57_dataset_name AND t.product_specification = 'S57'))
            WHERE ep.package_id = @PackageId
              AND t.state IN @States
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WITH (UPDLOCK, HOLDLOCK)
                  WHERE h.product_export_track_id = t.product_export_track_id);
            """, new { PackageId = packageId, States = new[] { ProductState.ReadyForDistribution, ProductState.Error, ProductState.Rejected } },
            tx, cancellationToken: token));
        if (count != 2)
            return null;
        var next = await db.QuerySingleAsync<long>(new CommandDefinition("""
            UPDATE dbo.EncPackage
            SET is_paused = @Paused, control_version = control_version + 1
            OUTPUT inserted.control_version
            WHERE package_id = @PackageId;
            """, new { PackageId = packageId, Paused = paused }, tx, cancellationToken: token));
        await tx.CommitAsync(CancellationToken.None);
        return next;
    }
}
