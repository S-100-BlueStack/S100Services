using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using S100FC.S128.FeatureTypes;

namespace ProductCatalogueAPI.Services.Export;

/// <summary>Resolves the dataset names sharing ENC history without including unrelated specifications.</summary>
internal static class RelatedProductDatasets
{
    /// <summary>Returns the canonical dataset and its mapped ENC peers, or just the standalone dataset.</summary>
    /// <param name="catalogue">Read-only authoritative product mappings.</param>
    /// <param name="electronicProduct">The resolved catalogue product whose history is requested.</param>
    /// <returns>Distinct canonical dataset names, in stable order.</returns>
    internal static IReadOnlyList<string> GetRelatedDatasetNames(IS128Catalogue catalogue, ElectronicProduct electronicProduct)
    {
        if (string.IsNullOrWhiteSpace(electronicProduct.datasetName))
            return [];

        var datasetName = electronicProduct.datasetName.Trim();
        if (ProductSpecificationNames.TryParse(electronicProduct.productSpecification?.name, out var sourceSpec, fromCatalogue: true) &&
            sourceSpec is ProductSpecification.S102 or ProductSpecification.S122)
            return [datasetName];

        var relatedDatasetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { datasetName };
        foreach (var specification in new[] { ProductSpecification.S57, ProductSpecification.S101 })
        {
            foreach (var mappedProduct in catalogue.GetMappedElectronicProducts(datasetName, specification.ToString()))
            {
                if (!string.IsNullOrWhiteSpace(mappedProduct.datasetName))
                    relatedDatasetNames.Add(mappedProduct.datasetName.Trim());
            }
        }

        return [.. relatedDatasetNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)];
    }
}
