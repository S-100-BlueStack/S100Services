using ProductCatalogueAPI.Models;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Catalogue;

/// <summary>Rejects ambiguous mappings before a cache generation or SQL membership is published.</summary>
internal static class Membership
{
    internal static CatalogueMember[] Validate(IEnumerable<CatalogueMember> source) {
        var entries = source.ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in entries) {
            if (!ValidName(m.DatasetName) || !names.Add(m.DatasetName) || m.Edition < 0 || m.Update < 0 ||
                m.Specification == "S-102" && m.Update != 0)
                throw new ProductMappingIntegrityException($"Conflicting identity or version for {m.DatasetName}.");
        }
        foreach (var group in entries.GroupBy(x => x.PackageName, StringComparer.OrdinalIgnoreCase)) {
            var primary = group.SingleOrDefault(x => x.DatasetName == group.Key);
            if (primary is null || group.Any(m => m.PackageName != group.Key) ||
                !(primary.Specification == "S-102" && group.Count() == 1 ||
                  primary.Specification == "S-101" && group.Count() <= 2 && group.All(x => x == primary || x.Specification == "S-57")))
                throw new ProductMappingIntegrityException($"Invalid package membership for {group.Key}.");
        }
        return entries;
    }

    internal static bool ValidName(string? name) =>
        name is { Length: > 0 and <= 64 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>Protect active work, including pending bathymetric production. New package snapshots may not yet have a primary product.</summary>
    internal static bool Busy(PackageSnapshot p) => p.Held || p.Jobs.Count > 0 || p.Products.Any(x => x.Current != null) ||
        (p.Pending != null || p.ExportFailed) && p.Products.Any(x => x.DatasetName == p.PackageName && x.ProductSpecification == "S-102");

    /// <summary>Only a registration retry may observe the entire target already applied.</summary>
    internal static bool Matches(PackageSnapshot p, IReadOnlyList<CatalogueMember> members, bool target = false) {
        var group = members.Where(x => x.PackageName == p.PackageName).ToArray();
        return group.Length == p.Products.Count && p.Products.All(x => group.Any(m =>
            m.DatasetName == x.DatasetName && m.Specification == x.ProductSpecification &&
            m.Edition == (target ? x.Current?.Edition : x.PublishedEdition) && m.Update == (target ? x.Current?.Update : x.PublishedUpdate)));
    }

}

/// <summary>Authoritative membership from an actual ProductMapping binding or a primary product.</summary>
public sealed record CatalogueMember(string PackageName, string DatasetName, string Specification, int Edition, int Update);