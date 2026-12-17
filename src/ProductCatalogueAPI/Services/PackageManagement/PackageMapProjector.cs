using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Models;

namespace ProductCatalogueAPI.Services.PackageManagement;

/// <summary>Join persisted package facts to the exact cached catalogue membership without deriving lifecycle status again.</summary>
internal static class PackageMapProjector
{
    internal static PackageMap[] Project(IEnumerable<PackageSnapshot> packages, IReadOnlyList<CatalogueMapMember> observation, string specification) {
        var byPackage = observation.ToLookup(x => x.Member.PackageName, StringComparer.Ordinal);
        var result = new List<PackageMap>();
        foreach (var package in packages) {
            if (package.Primary.ProductSpecification != specification) continue;
            var members = byPackage[package.PackageName].ToDictionary(x => (x.Member.DatasetName, x.Member.Specification));
            // Cache refresh and membership reconciliation are separate operations. Do not silently join a moved member.
            var matches = package.Products.Count == members.Count && package.Products.All(p => members.ContainsKey((p.DatasetName, p.ProductSpecification)));
            if (!matches && !package.CatalogueConflict) throw new CatalogueUnavailableException();
            var primary = members.GetValueOrDefault((package.Primary.DatasetName, specification));
            if (primary?.Aoi is null) continue;
            var products = package.Products.Select(p => {
                var member = members.GetValueOrDefault((p.DatasetName, p.ProductSpecification));
                return new PackageMapProduct(p.ProductId, p.DatasetName, p.ProductSpecification, p.PublishedEdition, p.PublishedUpdate,
                    package.StatusOf(p), member?.Aoi, member?.SpecificUsage, member?.OptimumDisplayScale);
            }).ToArray();
            result.Add(new(package.PackageId, package.PackageName,
                PackageSnapshot.Aggregate(products.Select(p => p.Status), package.Jobs, package.CatalogueConflict || package.ExportFailed),
                package.Held, package.CatalogueConflict, products));
        }
        return result.ToArray();
    }
}
