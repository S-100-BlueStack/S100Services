using ArcGIS.Core.Data;
using S100FC.S128.FeatureTypes;

namespace S100FC.ProductCatalogue.CatalogueMapping;

/// <summary>Reads the same ElectronicProduct and binding IDs for API lookup and Scheduler publication.</summary>
internal static class ElectronicProductSurfaceRows
{
    internal static IReadOnlyList<ElectronicProductCatalogueEntry> Read(FeatureClass surface, CancellationToken token, Action<ElectronicProduct, Feature>? readShape = null) {
        using var rows = surface.Search(new QueryFilter { WhereClause = "upper(ps) = 'S-128' AND code = 'ElectronicProduct'" }, true);
        var entries = new List<ElectronicProductCatalogueEntry>();
        while (rows.MoveNext()) {
            token.ThrowIfCancellationRequested();
            using var feature = (Feature)rows.Current;
            if (feature.IsNull("attributebindings"))
                continue;
            var product = AttributeFlattenExtensions.UnflattenFeatureType<ElectronicProduct>(Convert.ToString(feature["attributebindings"])!);
            if (string.IsNullOrWhiteSpace(product.datasetName))
                continue;
            entries.Add(new(feature.UID(), product, feature.IsNull("featurebindings") ? null : Convert.ToString(feature["featurebindings"])));
            readShape?.Invoke(product, feature);
        }
        return entries;
    }
}
