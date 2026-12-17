using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Contracts;

/// <summary>Compact package read model for map rendering; candidate history and action eligibility are not included.</summary>
public sealed record PackageMap(Guid PackageId, string PackageName, LifecycleStatus Status, bool Held, bool CatalogueConflict,
    PackageMapProduct[] Products);

/// <summary>Permanent product identity and published metadata. Only the primary product supplies the package footprint.</summary>
public sealed record PackageMapProduct(Guid ProductId, string DatasetName, string ProductSpecification, int PublishedEdition,
    int PublishedUpdate, LifecycleStatus Status, string? Aoi, int? SpecificUsage, long? OptimumDisplayScale);
