using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using S100FC.ProductCatalogue;
using static ProductCatalogueAPI.Catalogue.Membership;

namespace ProductCatalogueAPI.Services.PackageManagement;

/// <summary>Synchronizes complete authoritative observations without rebasing busy packages.</summary>
public sealed class MembershipService(WorkflowDatabase database)
{
    /// <summary>Reconcile a complete observation. An S-57 move locks both packages. No active reservation is rebased.</summary>
    internal Task<int> SyncAsync(IReadOnlyList<CatalogueMember> observation, CancellationToken token) =>
        database.Write(token, async tx => {
            var members = Validate(observation);
            var prior = await tx.Packages.List();
            var groups = members.ToLookup(x => x.PackageName, StringComparer.OrdinalIgnoreCase);
            var existing = prior.SelectMany(package => package.Products).ToDictionary(x => x.DatasetName, StringComparer.OrdinalIgnoreCase);
            var byName = prior.ToDictionary(package => package.PackageName, StringComparer.OrdinalIgnoreCase);
            var names = members.ToDictionary(x => x.DatasetName, StringComparer.OrdinalIgnoreCase);
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in prior) {
                var group = groups[package.PackageName].ToArray();
                if (!names.TryGetValue(package.PackageName, out var owner) || owner.PackageName != package.PackageName ||
                    Busy(package) && !Matches(package, group) && !(package.Accepted && Matches(package, group, true))) blocked.Add(package.PackageName);
                foreach (var old in package.Products) {
                    if (!names.TryGetValue(old.DatasetName, out var next)) { blocked.Add(package.PackageName); continue; }
                    if (next.Specification != old.ProductSpecification || next.DatasetName != old.DatasetName)
                        throw new ProductMappingIntegrityException($"Identity conflict for {old.DatasetName}.");
                    if ((next.Edition, next.Update).CompareTo((old.PublishedEdition, old.PublishedUpdate)) < 0)
                        blocked.Add(package.PackageName);
                }
            }
            var moves = members.Where(m => existing.TryGetValue(m.DatasetName, out var old) &&
                old.PackageId != byName.GetValueOrDefault(m.PackageName)?.PackageId).ToArray();
            int previous;
            do {
                previous = blocked.Count;
                foreach (var move in moves) {
                    var from = prior.Single(package => package.PackageId == existing[move.DatasetName].PackageId);
                    if (blocked.Contains(move.PackageName) || blocked.Contains(from.PackageName)) {
                        blocked.Add(from.PackageName);
                        blocked.Add(move.PackageName);
                    }
                }
            } while (previous != blocked.Count);
            foreach (var package in prior.Where(x => x.CatalogueConflict != blocked.Contains(x.PackageName)))
                await tx.Packages.SetConflict(package.PackageId, blocked.Contains(package.PackageName));
            var newPackages = new HashSet<Guid>();
            foreach (var group in members.GroupBy(m => m.PackageName).Where(g => !blocked.Contains(g.Key))) {
                if (!byName.TryGetValue(group.Key, out var package)) {
                    package = new() { PackageName = group.Key, PackageId = Guid.NewGuid() };
                    await tx.Packages.InsertPackage(package.PackageId, package.PackageName);
                    byName.Add(group.Key, package);
                    newPackages.Add(package.PackageId);
                }
            }
            // Move all peers in a single transaction, including swaps of two idle memberships.
            foreach (var m in members.Where(m => !blocked.Contains(m.PackageName))) {
                var package = byName[m.PackageName];
                // New snapshots have no members yet; Busy requires a persisted primary product.
                if (!newPackages.Contains(package.PackageId) && Busy(package)) continue;
                bool create = !existing.TryGetValue(m.DatasetName, out var old);
                if (old == null || old.PackageId != package.PackageId || old.PublishedEdition != m.Edition || old.PublishedUpdate != m.Update)
                    await tx.Packages.SaveMember(package.PackageId, m, create);
            }
            foreach (var package in byName.Values.Where(package => !blocked.Contains(package.PackageName) &&
                (newPackages.Contains(package.PackageId) || !Busy(package) && !Matches(package, groups[package.PackageName].ToArray()))))
                await tx.Packages.Record(package.PackageId, "CatalogueObserved", "S-128");
            return blocked.Count;
        });
}
