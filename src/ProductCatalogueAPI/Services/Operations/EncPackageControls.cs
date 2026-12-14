using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;

namespace ProductCatalogueAPI.Services.Operations;

/// <summary>Controls delivery for the exact active ENC snapshot using the shared System database.</summary>
public sealed class EncPackageControls(DbConnectionFactory connections)
{
    /// <summary>Updates a pre-send package only when both the selected snapshot and its observed control version still match.</summary>
    internal async Task<long?> SetPausedAsync(string source, Guid packageId, long version, bool paused, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var current = await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            SELECT control_version FROM dbo.EncPackage WITH (UPDLOCK, HOLDLOCK)
            WHERE package_id = @PackageId AND source_dataset_name = @Source
              AND s57_discarded = 0 AND s101_discarded = 0;
            """, new { PackageId = packageId, Source = source }, tx, cancellationToken: token));
        if (current != version)
            return null;
        var package = await db.QuerySingleAsync<EncPackage>(new CommandDefinition(
            EncPackageRepository.SelectHeaderSql + " WHERE package_id = @PackageId;", new { PackageId = packageId }, tx, cancellationToken: token));
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, package.S57DatasetName is { } mapped ? [package.SourceDatasetName, mapped] : [package.SourceDatasetName], token);
        var s101 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S101 && t.DatasetName.Equals(package.SourceDatasetName, StringComparison.OrdinalIgnoreCase));
        var s57 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S57 && t.DatasetName.Equals(package.S57DatasetName, StringComparison.OrdinalIgnoreCase));
        if (!ProductActionService.PackageActions(package, s101, s57, new(true, false, false)).Contains(paused ? ProductCatalogue.Contracts.ProductAction.Pause : ProductCatalogue.Contracts.ProductAction.Resume))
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
