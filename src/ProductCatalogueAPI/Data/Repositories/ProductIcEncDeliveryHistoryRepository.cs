using Dapper;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Database;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Reads a bounded history for an exact catalogue product and specification.</summary>
public interface IProductIcEncDeliveryHistoryRepository
{
    Task<ProductIcEncDeliveryHistoryResponse> GetAsync(string datasetName, string specification, CancellationToken token);
}

/// <summary>Projects delivery and decision records without reading any artifact bytes.</summary>
public sealed class ProductIcEncDeliveryHistoryRepository(DbConnectionFactory connections) : IProductIcEncDeliveryHistoryRepository
{
    /// <inheritdoc/>
    public async Task<ProductIcEncDeliveryHistoryResponse> GetAsync(string datasetName, string specification, CancellationToken token) {
        const int limit = 50;
        using var db = connections.Create();
        var rows = (await db.QueryAsync<DeliveryRow>(new CommandDefinition("""
            SELECT TOP (@Limit) d.delivery_id AS DeliveryId, d.status AS Status,
                r.edition_number AS Edition, r.update_number AS [Update], d.reserved_at_utc AS ReservedAtUtc,
                d.completed_at_utc AS CompletedAtUtc, CASE WHEN JSON_VALUE(j.payload, '$.Mode') = '1' THEN 'Simulation' ELSE d.acknowledgement_source END AS Source, d.acknowledged_at_utc AS DecisionAtUtc,
                CONVERT(bit, CASE WHEN JSON_VALUE(j.payload, '$.Mode') = '1' THEN 1 ELSE 0 END) AS IsSimulation
            FROM dbo.ProductDelivery d
            JOIN dbo.Job j ON j.job_id = d.job_id
            JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id
            JOIN dbo.ProductExportTrack t ON t.product_export_track_id = d.product_export_track_id
            JOIN dbo.Product p ON p.product_id = t.product_id
            WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification
            ORDER BY d.reserved_at_utc DESC, d.delivery_id DESC;
            """, new { DatasetName = datasetName, Specification = specification, Limit = limit + 1 }, cancellationToken: token))).ToArray();
        return new(datasetName, specification, "Available", rows.Length > limit, rows.Take(limit).Select(row => {
            var decision = row.Status is "Accepted" or "Rejected"
                ? new ProductIcEncDeliveryDecision(row.Status, row.Source, Utc(row.DecisionAtUtc)) : null;
            return new ProductIcEncDeliveryHistoryItem(row.DeliveryId, row.Edition, row.Update,
                DateTime.SpecifyKind(row.ReservedAtUtc, DateTimeKind.Utc), Utc(row.CompletedAtUtc), decision is null ? row.Status : "Delivered", decision) { IsSimulation = row.IsSimulation };
        }).ToArray());
    }

    private static DateTime? Utc(DateTime? time) => time is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : null;

    private sealed record DeliveryRow(Guid DeliveryId, string Status, int Edition, int Update, DateTime ReservedAtUtc,
        DateTime? CompletedAtUtc, string? Source, DateTime? DecisionAtUtc, bool IsSimulation);
}
