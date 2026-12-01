using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using S100FC.ProductCatalogue;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace ProductCatalogueAPI.Services.BathymetricSurfaces;

/// <summary>Resolves authoritative bathymetric datasets and projects their SQL-owned workflow state.</summary>
/// <param name="productManager">Provides the ArcGIS-backed S-128 catalogue.</param>
/// <param name="repository">Provides current bathymetric export and submission metadata.</param>
public sealed class BathymetricSurfaceService(IProductManager productManager, ProductExternalExportRepository repository)
{
    /// <summary>Existing IHO product metadata that identifies bathymetric rows in S-128 and SQL.</summary>
    internal const ProductSpecification Specification = ProductSpecification.S102;

    /// <summary>Loads bathymetric AOIs from the S-128 surface attribute bindings using the existing ArcGIS lane.</summary>
    /// <param name="token">Cancels the SQL projection and waiting for the ArcGIS result.</param>
    /// <returns>AOI geometries and current independent workflow status.</returns>
    public async Task<AOIResponse[]> GetAoisAsync(CancellationToken token) {
        var aois = await productManager.ElectronicProductManager.GetDatasetAOIs(Specification.ToString()).WaitAsync(token);
        if (aois.Count == 0)
            return [];
        var exports = (await repository.GetCurrentAsync(null, Specification, token)).ToDictionary(export => export.DatasetName, StringComparer.OrdinalIgnoreCase);
        return aois.Select(aoi => new AOIResponse {
            Geometry = aoi.Value,
            Attributes = new Attributes {
                DatasetName = aoi.Key,
                ProductSpecification = "S-102",
                BathymetricSurface = exports.GetValueOrDefault(aoi.Key.Trim())
                    ?? new ExternalProductExportResponse(aoi.Key, null, null, ExternalProductExportStatus.Idle, null, null, null, null)
            }
        }).ToArray();
    }

    /// <summary>Reads the independent workflow state for one current bathymetric dataset.</summary>
    internal async Task<ExternalProductExportResponse?> GetCurrentAsync(string name, CancellationToken token) {
        if (ResolveDataset(name)?.DatasetName is not string canonical)
            return null;
        return (await repository.GetCurrentAsync(canonical, Specification, token)).SingleOrDefault()
            ?? new ExternalProductExportResponse(canonical, null, null, ExternalProductExportStatus.Idle, null, null, null, null);
    }

    /// <summary>Resolves the canonical name of a dataset currently classified as a bathymetric surface.</summary>
    /// <param name="name">Caller-supplied dataset name.</param>
    /// <returns>The canonical name and published edition, or null when no usable bathymetric dataset matches.</returns>
    internal (string DatasetName, int PublishedEdition)? ResolveDataset(string name) {
        var product = productManager.ElectronicProductManager.ElectronicProduct(name, Specification.ToString());
        if (product?.datasetName is not string catalogueName)
            return null;

        var datasetName = catalogueName.Trim();
        return IsDatasetName(datasetName) ? (datasetName, product.editionNumber ?? 0) : null;
    }

    /// <summary>Reads the exact dataset version directly from S-128 for a producer mutation or delivery fence.</summary>
    internal async Task<ElectronicProductVersion?> ReadPublishedVersionAsync(string name, CancellationToken token) {
        var version = await productManager.ElectronicProductManager.ReadElectronicProductVersionAsync(name, Specification.ToString(), token);
        if (version is null || !IsDatasetName(version.DatasetName) || !string.Equals(version.DatasetName, name, StringComparison.OrdinalIgnoreCase))
            return null;

        // Some unissued bathymetric records predate explicit edition and update fields.
        return version with { Edition = version.Edition ?? 0, Update = version.Update ?? 0 };
    }

    /// <summary>Checks that a dataset name can be used in an API route and FTP directory.</summary>
    /// <param name="name">Name to check.</param>
    /// <returns>Whether the name meets the SQL size and permitted character constraints.</returns>
    internal static bool IsDatasetName(string? name) =>
        name is { Length: >= 1 and <= 64 } && DatasetStem(name) is { Length: > 0 } stem
        && stem.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    /// <summary>Normalizes a catalogue name to the HDF5 filename stem.</summary>
    /// <param name="name">Catalogue dataset name with or without the HDF5 extension.</param>
    /// <returns>The filename stem used for exchange-set validation.</returns>
    internal static string DatasetStem(string name) => name.EndsWith(".h5", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
}
