namespace ProductCatalogueAPI.Contracts;
public sealed record EncPackagePauseRequest(Guid PackageId, string? ExpectedControlVersion);
public sealed record EncPackageDiscardRequest(Guid PackageId);

/// <summary>Targets the exact active shared snapshot for simulated delivery.</summary>
/// <param name="PackageId">Package identity returned by the authoritative action snapshot.</param>
public sealed record EncPackageSendRequest(Guid PackageId);

/// <summary>Targets an exact failed package; this is not an external provider acceptance notice.</summary>
/// <param name="PackageId">Failed snapshot identity returned by the authoritative action endpoint.</param>
public sealed record EncPackageAcknowledgeRequest(Guid PackageId);
