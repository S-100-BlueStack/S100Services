namespace ProductCatalogueAPI.Contracts;

public sealed record ProductIcEncDeliveryHistoryResponse(
    string DatasetName, string ProductSpecification, string Availability, bool? HasMore,
    IReadOnlyList<ProductIcEncDeliveryHistoryItem> Items)
{
    public static ProductIcEncDeliveryHistoryResponse Unavailable(string datasetName, string specification) =>
        new(datasetName, specification, "Unavailable", null, []);
}

public sealed record ProductIcEncDeliveryHistoryItem(
    Guid DeliveryId, int Edition, int Update, DateTime ReservedAtUtc, DateTime? CompletedAtUtc,
    string? TransportStatus, ProductIcEncDeliveryDecision? Decision);

public sealed record ProductIcEncDeliveryDecision(string Outcome, string? Source, DateTime? RecordedAtUtc);

