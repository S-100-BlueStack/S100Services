namespace ProductCatalogueAPI.Contracts;
public sealed record EncPackagePauseRequest(Guid PackageId, string? ExpectedControlVersion);
public sealed record EncPackageDiscardRequest(Guid PackageId);

/// <summary>Targets the exact active shared snapshot for paired delivery.</summary>
/// <param name="PackageId">Package identity returned by the authoritative action snapshot.</param>
public sealed record EncPackageSendRequest(Guid PackageId);

/// <summary>Records an operator acknowledgement of exact provider rejections in an active package.</summary>
/// <param name="PackageId">Failed snapshot identity returned by the authoritative action endpoint.</param>
/// <param name="RejectedDeliveryIds">Exact current rejected delivery IDs returned by the package actions endpoint.</param>
public sealed record EncPackageAcknowledgeRequest(Guid PackageId, Guid[] RejectedDeliveryIds);
