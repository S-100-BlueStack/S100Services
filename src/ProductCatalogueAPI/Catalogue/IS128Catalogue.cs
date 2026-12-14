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

    /// <summary>Reads published version data from the current complete catalogue observation.</summary>
    Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token);

    /// <summary>Refreshes the catalogue before verifying an irreversible single-dataset transfer.</summary>
    Task<ElectronicProductVersion?> ReadFreshElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) =>
        ReadElectronicProductVersionAsync(datasetName, specification, token);

    /// <summary>Reads the source and its single mapped S-57 member from the same catalogue observation.</summary>
    Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token);

    /// <summary>Refreshes the authoritative catalogue for irreversible transfer or confirmation of a completed S-128 write.</summary>
    Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadFreshMappedEncVersionsAsync(string source, CancellationToken token);

    /// <summary>Whether the current catalogue observation is available and recent enough to admit new work, without starting a scan.</summary>
    bool IsAvailable { get; }

    /// <summary>Confirms both the exact accepted S-102 application marker and current product metadata using a fresh read-only observation.</summary>
    Task<bool> HasBathymetricRegistrationAsync(BathymetricRegistrationIdentity identity, CancellationToken token) => Task.FromResult(false);

    /// <summary>Reads both published ENC members from one catalogue observation.</summary>
    async Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadPublicationVersionsAsync(string source, string target, CancellationToken token) =>
        (await ReadElectronicProductVersionAsync(source, "S101", token), await ReadElectronicProductVersionAsync(target, "S57", token));

    /// <summary>Reads WGS84 AOI rectangles for the requested product specification.</summary>
    Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token = default);

    /// <summary>Returns the stored S-128 footprint for the exact dataset and specification, or null when its Surface geometry is absent.</summary>
    Task<string?> GetDatasetBoundary(string datasetName, string specification, CancellationToken token = default);
}
