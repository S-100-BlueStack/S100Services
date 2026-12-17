using S100FC.ProductCatalogue;
using S100FC.ProductCatalogue.CatalogueMapping;
using S100FC.S128.FeatureTypes;

namespace ProductCatalogueAPI.Catalogue;

/// <summary>One complete managed projection of the S-128 surface; no ArcGIS handles escape the reader lane.</summary>
internal sealed class S128CatalogueSnapshot
{
    private readonly Dictionary<(string Name, string Specification), ElectronicProduct> _products;
    private readonly Dictionary<(string Name, string Specification), ElectronicProductVersion> _versions;
    private readonly Dictionary<string, (ElectronicProductVersion? S101, ElectronicProductVersion? S57)> _encPairs;
    private readonly ElectronicProductMappingIndex _mapping;
    private readonly Dictionary<string, Dictionary<string, string>> _aois = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Name, string Specification), string> _boundaries = new();

    /// <summary>Builds all lookup indexes before the snapshot is made visible to request threads.</summary>
    /// <param name="entries">Unflattened ElectronicProducts and their feature binding identities.</param>
    /// <param name="geometries">Managed geometry JSON captured during the same surface scan.</param>
    internal S128CatalogueSnapshot(IReadOnlyList<ElectronicProductCatalogueEntry> entries, IEnumerable<DatasetGeometry> geometries) {
        _mapping = ElectronicProductMappingIndex.Create(entries);
        var ordered = entries.OrderBy(entry => NormalizeSpecification(entry.Product.productSpecification?.name) == "S101" ? 0 : 1).ToArray();
        _products = ordered.GroupBy(entry => Identity(entry.Product.datasetName!, entry.Product.productSpecification?.name))
            .ToDictionary(group => group.Key, group => group.First().Product);
        _versions = _products.ToDictionary(pair => pair.Key,
            pair => new ElectronicProductVersion(pair.Value.datasetName!.Trim(), pair.Value.editionNumber, pair.Value.updateNumber));
        _encPairs = new(StringComparer.Ordinal);
        foreach (var (identity, version) in _versions) {
            if (identity.Specification != "S101")
                continue;
            var mapped = _mapping.GetMapped(version.DatasetName, "S57", "S101");
            _encPairs.Add(identity.Name, mapped switch {
                [] => (version, null),
                [var target] when target.datasetName is { } name && Version(name, "S57") is { } member => (version, member),
                _ => (null, null)
            });
        }
        var members = new List<CatalogueMember>();
        foreach (var (key, version) in _versions) {
            if (key.Specification is not ("S101" or "S102")) continue;
            if (key.Specification == "S101" && EncVersions(version.DatasetName).S101 is null)
                throw new ProductMappingIntegrityException($"Ambiguous S-57 membership for {version.DatasetName}.");
            Add(version.DatasetName, version, key.Specification == "S101" ? "S-101" : "S-102");
            if (EncVersions(version.DatasetName).S57 is { } mapped && key.Specification == "S101")
                Add(version.DatasetName, mapped, "S-57");
        }
        if (_versions.Keys.Count(k => k.Specification == "S57") != members.Count(m => m.Specification == "S-57"))
            throw new ProductMappingIntegrityException("Every S-57 product requires one authoritative S-101 mapping.");
        Members = Membership.Validate(members);

        void Add(string name, ElectronicProductVersion version, string specification) {
            if (version.Edition is not int edition || specification == "S-102" && version.Update != 0 || edition > 0 && version.Update is null)
                throw new ProductMappingIntegrityException($"Missing published version for {version.DatasetName}.");
            members.Add(new(name, version.DatasetName, specification, edition, version.Update ?? 0));
        }

        foreach (var geometry in geometries) {
            if (geometry.Aoi is { } aoi) {
                var specification = NormalizeSpecification(geometry.Specification);
                if (!_aois.TryGetValue(specification, out var rectangles))
                    _aois.Add(specification, rectangles = new(StringComparer.OrdinalIgnoreCase));
                rectangles.Add(geometry.DatasetName.Trim(), aoi);
            }
            if (geometry.Boundary is { } boundary)
                _boundaries.Add(Identity(geometry.DatasetName, geometry.Specification), boundary);
        }
    }

    internal IReadOnlyList<CatalogueMember> Members { get; }

    /// <summary>Number of distinct dataset/specification identities.</summary>
    internal int ProductCount => _products.Count;
    /// <summary>Number of unambiguously linked S-101/S-57 pairs.</summary>
    internal int EncPairCount => _encPairs.Values.Count(pair => pair.S101 is not null && pair.S57 is not null);
    /// <summary>Reads one exact identity without inferring an association from its name.</summary>
    internal ElectronicProduct? Product(string name, string specification) => _products.GetValueOrDefault(Identity(name,specification));

    /// <summary>Returns related products based only on ProductMapping bindings, not dataset naming conventions.</summary>
    internal IReadOnlyList<ElectronicProduct> Mapped(string name, string specification) => _mapping.GetMapped(name, specification);

    /// <summary>Returns the independently captured published edition and update for one exact identity.</summary>
    internal ElectronicProductVersion? Version(string name, string specification) => _versions.GetValueOrDefault(Identity(name, specification));

    /// <summary>Looks up the independently published ENC members from the same observation.</summary>
    internal (ElectronicProductVersion? S101, ElectronicProductVersion? S57) EncVersions(string source) => _encPairs.GetValueOrDefault(NormalizeName(source));

    /// <summary>Read metadata without another native scan or mixing cache generations.</summary>
    internal CatalogueMapMember[] MapMembers() => Members.Select(member => {
        var product = Product(member.DatasetName, member.Specification)!;
        var aoi = member.DatasetName == member.PackageName
            && _aois.TryGetValue(NormalizeSpecification(member.Specification), out var rectangles)
            ? rectangles.GetValueOrDefault(member.DatasetName) : null;
        return new CatalogueMapMember(member, aoi,
            product.specificUsage is { } usage ? Convert.ToInt32(usage) : null,
            product.optimumDisplayScale is { } scale ? Convert.ToInt64(scale) : null);
    }).ToArray();

    /// <summary>Returns a copy so callers cannot mutate the shared geometry index.</summary>
    internal Dictionary<string, string> Aois(string specification) => _aois.TryGetValue(NormalizeSpecification(specification), out var rectangles)
        ? new(rectangles, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads the exact Surface footprint, preserving its original spatial reference.</summary>
    /// <param name="datasetName">The canonical S-128 dataset name.</param>
    /// <param name="specification">The specification of the geometry owner.</param>
    /// <returns>The Esri JSON footprint, or null if the product has no geometry.</returns>
    internal string? Boundary(string datasetName, string specification) => _boundaries.GetValueOrDefault(Identity(datasetName, specification));

    internal static string NormalizeSpecification(string? specification) => specification?.Replace("-", "", StringComparison.Ordinal).Trim().ToUpperInvariant() ?? "";
    private static string NormalizeName(string name) => name.Trim().ToUpperInvariant();
    private static (string Name, string Specification) Identity(string name, string? specification) => (NormalizeName(name), NormalizeSpecification(specification));

    /// <summary>Geometry values captured on the ArcGIS lane for one dataset.</summary>
    /// <param name="DatasetName">Exact S-128 dataset name.</param>
    /// <param name="Specification">Product specification from the unflattened product.</param>
    /// <param name="Aoi">WGS84 extent rectangle JSON, if geometry is available.</param>
    /// <param name="Boundary">Original Surface geometry JSON, if available.</param>
    internal sealed record DatasetGeometry(string DatasetName, string? Specification, string? Aoi, string? Boundary);
}
