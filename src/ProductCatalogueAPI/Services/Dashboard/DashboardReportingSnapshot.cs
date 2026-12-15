using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Dashboard;

/// <summary>Lightweight SQL projections; artifact content and email bodies are never loaded.</summary>
public sealed record DashboardReportingSnapshot(
    IReadOnlyList<DashboardDeliveryRecord> Deliveries,
    IReadOnlyList<DashboardProduct> Products,
    IReadOnlyList<DashboardArtifactRecord> Artifacts);

public sealed class DashboardDeliveryRecord
{
    public Guid Id { get; set; }
    public Guid CandidateId { get; set; }
    public string DatasetName { get; set; } = string.Empty;
    public string ProductSpecification { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime ReservedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? AcknowledgedAtUtc { get; set; }
}

public sealed class DashboardProduct
{
    public Guid ProductId { get; set; }
    public string DatasetName { get; set; } = string.Empty;
    public string ProductSpecification { get; set; } = string.Empty;
    public LifecycleStatus State { get; set; }
    public bool Held { get; set; }
}

public sealed class DashboardArtifactRecord
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public Guid? CandidateId { get; set; }
    public string DatasetName { get; set; } = string.Empty;
    public string ProductSpecification { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public int? Edition { get; set; }
    public int? Update { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
