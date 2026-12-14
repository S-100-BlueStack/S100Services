using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;

namespace ProductCatalogueAPI.Services.Export;

/// <summary>
/// Identifies the product track selected from the S-128 catalogue.
/// </summary>
public sealed record ExportProductIdentity(string DatasetName, ProductSpecification ProductSpecification);

/// <summary>
/// Resolves export products from catalogue data rather than from dataset-name conventions.
/// </summary>
public static class ExportProductResolver
{
    /// <summary>
    /// Resolves the product whose dataset name was supplied by the caller.
    /// </summary>
    /// <param name="productManager">The S-128-backed electronic product manager.</param>
    /// <param name="datasetName">The dataset name used to locate the catalogue row.</param>
    /// <returns>The canonical dataset name and product specification, or <see langword="null"/> when no row exists.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="productManager"/> is <see langword="null"/>.</exception>
    /// <exception cref="ProductMappingIntegrityException">Thrown when the catalogue row has no usable identity or uses an unsupported specification value.</exception>
    /// <param name="specification">Optional exact specification used to disambiguate a reused name.</param>
    public static ExportProductIdentity? Resolve(IS128Catalogue productManager, string datasetName, ProductSpecification? specification = null)
    {
        ArgumentNullException.ThrowIfNull(productManager);

        var product = specification is ProductSpecification required
            ? ReadExact(productManager, datasetName, required)
            : productManager.ResolveExportProduct(datasetName);
        if (product is null)
            return null;

        if (string.IsNullOrWhiteSpace(product.datasetName))
            throw new ProductMappingIntegrityException($"The S-128 ElectronicProduct for '{datasetName}' has no datasetName.");

        return new(product.datasetName.Trim(), specification ?? ParseProductSpecification(product.productSpecification?.name, datasetName));
    }

    /// <summary>Finds a catalogue product by both dataset name and specification.</summary>
    /// <param name="catalogue">Current read-only S-128 catalogue.</param>
    /// <param name="datasetName">The requested product name.</param>
    /// <param name="specification">The required specification.</param>
    /// <returns>The exact product, or null when the supplied identity does not match.</returns>
    public static ElectronicProduct? ReadExact(IS128Catalogue catalogue, string datasetName, ProductSpecification specification) {
        var product = catalogue.ElectronicProduct(datasetName, specification.ToString());
        if (product is null || !string.Equals(product.datasetName?.Trim(), datasetName.Trim(), StringComparison.OrdinalIgnoreCase))
            return null;
        return ProductSpecificationNames.TryParse(product.productSpecification?.name, out var actual, fromCatalogue: true) && actual == specification
            ? product : null;
    }

    /// <summary>Resolves the canonical S-101 source of an ENC request without inferring a mapping from its name.</summary>
    /// <param name="catalogue">The current S-128 catalogue.</param>
    /// <param name="product">The uniquely resolved requested dataset.</param>
    /// <returns>The source name, or null when the S-57 mapping is missing or ambiguous.</returns>
    public static string? ResolveEncSource(IS128Catalogue catalogue, ExportProductIdentity product) {
        if (product.ProductSpecification == ProductSpecification.S101)
            return product.DatasetName;
        if (product.ProductSpecification != ProductSpecification.S57)
            return null;
        var sources = catalogue.GetMappedElectronicProducts(product.DatasetName, "S101");
        return sources is [var source] && !string.IsNullOrWhiteSpace(source.datasetName)
            ? source.datasetName.Trim() : null;
    }

    /// <summary>
    /// Converts the product-specification value stored in an S-128 feature binding into the API enum.
    /// </summary>
    /// <param name="value">The stored specification value, with or without the S-100 hyphen.</param>
    /// <param name="datasetName">The dataset used to provide diagnostic context.</param>
    /// <returns>The supported API product specification.</returns>
    /// <exception cref="ProductMappingIntegrityException">Thrown when the value is missing or is not a supported product specification.</exception>
    public static ProductSpecification ParseProductSpecification(string? value, string datasetName)
    {
        return ProductSpecificationNames.TryParse(value, out var specification, fromCatalogue: true) &&
            specification is ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102
            ? specification.Value
            : throw new ProductMappingIntegrityException($"The S-128 ElectronicProduct '{datasetName}' has unsupported product specification '{value ?? "<missing>"}'.");
    }
}
