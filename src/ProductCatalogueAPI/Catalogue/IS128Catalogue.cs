using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;

namespace ProductCatalogueAPI.Catalogue;

/// <summary>Read-only projection of ElectronicProduct rows and their ProductMapping associations.</summary>
public interface IS128Catalogue : IEnumerable<string>
{
    /// <summary>Reads the preferred catalogue row, or the exact row when a specification is supplied.</summary>
    ElectronicProduct? ElectronicProduct(string name, string? specification = null);

    /// <summary>Resolves an export identity and rejects names shared by different specifications.</summary>
    ElectronicProduct? ResolveExportProduct(string name);

    /// <summary>Reads related products from S-128 association bindings.</summary>
    IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification);

    /// <summary>Reads fresh published version data for an API mutation fence.</summary>
    Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token);

    /// <summary>Reads the source and its single mapped S-57 member from one S-128 surface scan.</summary>
    Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token);

    /// <summary>Reads both published ENC members from one catalogue surface scan.</summary>
    async Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadPublicationVersionsAsync(string source, string target, CancellationToken token) =>
        (await ReadElectronicProductVersionAsync(source, "S101", token), await ReadElectronicProductVersionAsync(target, "S57", token));

    /// <summary>Reads WGS84 AOI rectangles for the requested product specification.</summary>
    Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token = default);

    /// <summary>Returns the stored S-101 footprint as Esri JSON.</summary>
    Task<string> GetDatasetBoundary(string datasetName, CancellationToken token = default);
}
