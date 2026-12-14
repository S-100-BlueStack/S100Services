using System.IO.Compression;
using System.Text.Json;
using ArcGIS.Core.Data;
using S100FC.S128.FeatureTypes;
using S100FC;
using S100FC.ProductCatalogue.CatalogueMapping;

namespace S100FC.ProductCatalogue;

public partial class ProductManagerGDB
{
    /// <summary>Writes the accepted S-102 metadata and exact registration marker in one geodatabase edit.</summary>
    async Task IElectronicProductManager.PublishAcceptedBathymetricAsync(BathymetricRegistrationIdentity identity, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(identity);
        if (!identity.IsValid()) throw new ArgumentException("Incomplete accepted S-102 application identity.", nameof(identity));
        await Dispatch(() => {
            cancellationToken.ThrowIfCancellationRequested();
            using var surface = _geodatabase!.OpenDataset<FeatureClass>(QualifyTableName("surface"));
            using var attachment = _geodatabase.OpenDataset<Table>(QualifyTableName("attachment"));
            ElectronicProduct? updated = null;
            _geodatabase.ApplyEdits(() => {
                cancellationToken.ThrowIfCancellationRequested();
                var products = ElectronicProductSurfaceRows.Read(surface, cancellationToken).Where(row => identity.IsTarget(row.Product)).ToArray();
                if (products is not [var existing])
                    throw new ProductMappingIntegrityException("An accepted S-102 dataset must match exactly one existing ElectronicProduct.");
                if (identity.HasMarker(attachment, cancellationToken)) {
                    if (!identity.Matches(existing.Product))
                        throw new CatalogueVersionConflictException("The S-102 registration marker exists but the authoritative metadata changed.");
                    return;
                }
                if (existing.Product.editionNumber != identity.BaseEdition || existing.Product.updateNumber != 0)
                    throw new CatalogueVersionConflictException("The S-102 authoritative base version changed without exact application evidence.");

                using (var cursor = surface.Search(new QueryFilter { WhereClause = "upper(ps) = 'S-128' AND code = 'ElectronicProduct'" }, false)) {
                    while (cursor.MoveNext()) {
                        cancellationToken.ThrowIfCancellationRequested();
                        using var row = cursor.Current;
                        if (row.IsNull("attributebindings")) continue;
                        var product = AttributeFlattenExtensions.UnflattenFeatureType<ElectronicProduct>(Convert.ToString(row["attributebindings"])!);
                        if (!identity.IsTarget(product)) continue;
                        if (updated is not null || product.editionNumber != identity.BaseEdition || product.updateNumber != 0)
                            throw new ProductMappingIntegrityException("The S-102 product changed during application.");
                        product.editionNumber = identity.Edition;
                        product.updateNumber = 0;
                        product.issueDate = identity.IssueDate;
                        product.typeOfProductFormat = BathymetricRegistrationIdentity.Hdf5Format;
                        product.notForNavigation = identity.NotForNavigation;
                        // A new edition supersedes the old update date. Other configured catalogue metadata and AOI geometry remain untouched.
                        product.updateDate = null;
                        row["attributebindings"] = product.Flatten();
                        row.Store();
                        updated = product;
                    }
                }
                if (updated is null) throw new ProductMappingIntegrityException("The S-102 product disappeared during application.");
                // The exact accepted exchange set and report remain in the System DB; this compact marker proves
                // which bytes and external decision were applied without storing a second HDF5 dataset in S-128.
                var marker = JsonSerializer.Serialize(new { BathymetricRegistration = identity });
                using var buffer = attachment.CreateRowBuffer();
                buffer["ps"] = "S-128.NuvionPro";
                buffer["code"] = nameof(Dataset);
                buffer["json"] = marker;
                using var data = new MemoryStream();
                using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true)) {
                    using var entry = zip.CreateEntry("registration.json").Open();
                    JsonSerializer.Serialize(entry, identity);
                }
                data.Position = 0;
                buffer["data_size"] = data.Length;
                buffer["data"] = data;
                using var created = attachment.CreateRow(buffer);
            });
            if (updated is not null) AddElectronicProduct(updated);
        });
    }
}
