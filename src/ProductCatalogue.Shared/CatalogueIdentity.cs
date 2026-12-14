namespace S100FC.ProductCatalogue;

/// <summary>Published edition and update from an exact S-128 ElectronicProduct.</summary>
public sealed record ElectronicProductVersion(
    string DatasetName,
    int? Edition,
    int? Update
);

public sealed class ProductDataIntegrityException(
    string datasetName,
    int exactMatchCount
) : Exception($"Multiple exact ElectronicProduct rows were found for dataset '{datasetName}'.")
{
    public string DatasetName { get; } = datasetName;
    public int ExactMatchCount { get; } = exactMatchCount;
}

public sealed class ProductMappingIntegrityException(string message) : Exception(message);

/// <summary>Signals a changed authoritative base or conflicting application evidence that needs operator review.</summary>
public sealed class CatalogueVersionConflictException(string message) : InvalidOperationException(message);
