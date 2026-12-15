using ProductCatalogueAPI.Production;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Catalogue;

internal static partial class Membership
{
    /// <summary>Reconcile a complete observation. An S-57 move locks both packages. No active reservation is rebased.</summary>
    internal static Task<int> Sync(PackageStore store, IReadOnlyList<CatalogueMember> observation, CancellationToken token) =>
        store.Run(token, async sql => {
            var members = Validate(observation);
            var prior = await sql.Packages();
            var groups = members.ToLookup(x => x.PackageName, StringComparer.OrdinalIgnoreCase);
            var existing = prior.SelectMany(p => p.Products).ToDictionary(x => x.DatasetName, StringComparer.OrdinalIgnoreCase);
            var byName = prior.ToDictionary(p => p.PackageName, StringComparer.OrdinalIgnoreCase);
            var names = members.ToDictionary(x => x.DatasetName, StringComparer.OrdinalIgnoreCase);
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in prior) {
                var group = groups[p.PackageName].ToArray();
                if (!names.TryGetValue(p.PackageName, out var owner) || owner.PackageName != p.PackageName ||
                    Busy(p) && !Matches(p, group) && !(p.Accepted && Matches(p, group, true))) blocked.Add(p.PackageName);
                foreach (var old in p.Products) {
                    if (!names.TryGetValue(old.DatasetName, out var next)) { blocked.Add(p.PackageName); continue; }
                    if (next.Specification != old.ProductSpecification || next.DatasetName != old.DatasetName)
                        throw new ProductMappingIntegrityException($"Identity conflict for {old.DatasetName}.");
                    if ((next.Edition, next.Update).CompareTo((old.PublishedEdition, old.PublishedUpdate)) < 0)
                        blocked.Add(p.PackageName);
                }
            }
            var moves = members.Where(m => existing.TryGetValue(m.DatasetName, out var old) &&
                old.PackageId != byName.GetValueOrDefault(m.PackageName)?.PackageId).ToArray();
            int previous;
            do {
                previous = blocked.Count;
                foreach (var move in moves) {
                    var from = prior.Single(p => p.PackageId == existing[move.DatasetName].PackageId);
                    if (blocked.Contains(move.PackageName) || blocked.Contains(from.PackageName)) {
                        blocked.Add(from.PackageName);
                        blocked.Add(move.PackageName);
                    }
                }
            } while (previous != blocked.Count);
            foreach (var p in prior.Where(x => x.CatalogueConflict != blocked.Contains(x.PackageName)))
                await sql.Exec("UPDATE dbo.Package SET catalogue_conflict=@blocked WHERE package_id=@PackageId", new { p.PackageId, blocked = blocked.Contains(p.PackageName) });
            foreach (var group in members.GroupBy(m => m.PackageName).Where(g => !blocked.Contains(g.Key))) {
                if (!byName.TryGetValue(group.Key, out var p)) {
                    p = new() { PackageName = group.Key, PackageId = Guid.NewGuid() };
                    await sql.Exec("INSERT dbo.Package(package_id,package_name) VALUES(@PackageId,@PackageName)", p);
                    byName.Add(group.Key, p);
                }
            }
            // Move all peers in a single transaction, including swaps of two idle memberships.
            foreach (var m in members.Where(m => !blocked.Contains(m.PackageName))) {
                var p = byName[m.PackageName];
                if (Busy(p)) continue;
                var args = new { p.PackageId, m.DatasetName, m.Specification, m.Edition, m.Update };
                if (!existing.TryGetValue(m.DatasetName, out var old))
                    await sql.Exec("""
                        INSERT dbo.Product(product_id,package_id,dataset_name,product_specification,published_edition,published_update)
                        VALUES(NEWID(),@PackageId,@DatasetName,@Specification,@Edition,@Update)
                        """, args);
                else if (old.PackageId != p.PackageId || old.PublishedEdition != m.Edition || old.PublishedUpdate != m.Update)
                    await sql.Exec("""
                        UPDATE dbo.Product SET package_id=@PackageId,published_edition=@Edition,published_update=@Update WHERE dataset_name=@DatasetName
                        """, args);
            }
            foreach (var p in byName.Values.Where(p => !blocked.Contains(p.PackageName) && !Busy(p) && !Matches(p, groups[p.PackageName].ToArray())))
                await sql.Record(p.PackageId, "CatalogueObserved", "S-128");
            return blocked.Count;
        });
}