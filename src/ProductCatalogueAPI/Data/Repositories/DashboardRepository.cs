using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Models;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Reads live transfers, file metadata and activity over one consistent UTC interval.</summary>
internal sealed class DashboardRepository(SqlSession db)
{
    internal async Task<(DashboardDeliveryRecord[] Deliveries, DashboardArtifactRecord[] Files, DashboardActivityResponse[] Events)> Read(DateTimeOffset start, DateTimeOffset end, string? dataset) {
        var scope = new { start, end, dataset };
        var deliveries = await db.Rows<DashboardDeliveryRecord>("""
            SELECT d.delivery_id Id,d.candidate_id,p.dataset_name,p.product_specification,
              CASE WHEN d.decision=0 THEN 'Accepted' WHEN d.decision=1 THEN 'Rejected'
                   WHEN d.state=1 THEN 'Uncertain' ELSE 'Delivered' END Status,
              CAST(d.reserved_at_utc AS datetime2) ReservedAtUtc, CAST(d.completed_at_utc AS datetime2) CompletedAtUtc,
              CAST(d.acknowledged_at_utc AS datetime2) AcknowledgedAtUtc
            FROM dbo.CandidateDelivery d JOIN dbo.Candidate c ON d.candidate_id=c.candidate_id JOIN dbo.Product p ON c.product_id=p.product_id
            WHERE d.mode=2 AND d.state IN (1,3) AND (@dataset IS NULL OR p.dataset_name=@dataset)
              AND d.reserved_at_utc<@end AND COALESCE(d.acknowledged_at_utc,d.completed_at_utc,d.reserved_at_utc)>=@start
            """, scope);
        var files = await db.Rows<DashboardArtifactRecord>("""
            SELECT a.artifact_id Id,p.product_id,c.candidate_id,p.dataset_name,p.product_specification,a.kind,a.file_name,c.edition,
                c.update_number AS [Update], CAST(a.created_at_utc AS datetime2) CreatedAtUtc
            FROM dbo.CandidateArtifact a JOIN dbo.Candidate c ON a.candidate_id=c.candidate_id JOIN dbo.Product p ON c.product_id=p.product_id
            WHERE a.created_at_utc>=@start AND a.created_at_utc<@end AND (@dataset IS NULL OR p.dataset_name=@dataset)
            """, scope);
        var events = await db.Rows<DashboardActivityResponse>("""
            SELECT CONVERT(varchar(24),h.event_id) Id,h.at_utc AS [Timestamp],p.dataset_name,k.package_name,p.product_specification,
                h.operation Type,h.operation Title,h.actor,c.edition,c.update_number AS [Update],CONVERT(varchar(2),h.status) Status,
                CASE WHEN h.status IN (9,10) THEN 'critical' ELSE 'info' END Severity
            FROM dbo.PackageHistory h JOIN dbo.Product p ON h.product_id=p.product_id JOIN dbo.Package k ON k.package_id=h.package_id
            LEFT JOIN dbo.Candidate c ON h.candidate_id=c.candidate_id
            WHERE h.at_utc>=@start AND h.at_utc<@end AND (@dataset IS NULL OR p.dataset_name=@dataset)
            """, scope);
        return (deliveries, files, events);
    }
}
