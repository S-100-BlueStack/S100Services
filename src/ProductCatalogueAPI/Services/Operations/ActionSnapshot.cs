using System.Security.Cryptography;
using System.Text;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI;

/// <summary>Identifies the revisions seen by an operator. This is a precondition, never an authorization grant.</summary>
internal static class ActionSnapshot
{
    internal const string Header = "X-Action-Snapshot";

    internal static string? Dataset(Guid? revision) => revision is Guid id ? Hash($"dataset/{id:N}") : null;

    internal static string Package(Guid id, Guid? primary, Guid? mapped) => Hash($"package/{id:N}/{primary:N}/{mapped:N}");

    internal static string Package(EncPackage package, IEnumerable<ProductExportTrackRecord> tracks) {
        Guid? Revision(ProductSpecification specification, string? name) => tracks.SingleOrDefault(t =>
            t.ProductSpecification == specification && string.Equals(t.DatasetName, name, StringComparison.OrdinalIgnoreCase))?.LatestRevisionId;
        return Package(package.Id, Revision(ProductSpecification.S101, package.SourceDatasetName), Revision(ProductSpecification.S57, package.S57DatasetName));
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
