using System.Text.Json;
using S100FC.S128.FeatureAssociation;
using S100FC.S128.FeatureTypes;

namespace S100FC.ProductCatalogue.CatalogueMapping;

internal sealed record ElectronicProductCatalogueEntry(string FeatureId, ElectronicProduct Product, string? FeatureBindings);

/// <summary>
/// Resolves S-128 ElectronicProduct relationships exclusively through ProductMapping feature bindings.
/// Dataset names identify products but are never used to infer relationships between products.
/// </summary>
internal sealed class ElectronicProductMappingIndex
{
    private sealed record ProductIdentity(string ProductSpecification, string DatasetName);

    private readonly Dictionary<ProductIdentity, ElectronicProduct> _productsByIdentity;
    private readonly Dictionary<ProductIdentity, HashSet<ProductIdentity>> _relationships;

    private ElectronicProductMappingIndex(Dictionary<ProductIdentity, ElectronicProduct> productsByIdentity, Dictionary<ProductIdentity, HashSet<ProductIdentity>> relationships) {
        _productsByIdentity = productsByIdentity;
        _relationships = relationships;
    }

    public static ElectronicProductMappingIndex Empty { get; } = Create([]);

    /// <summary>
    /// Resolves a product by its own dataset name and rejects duplicate names across product specifications.
    /// </summary>
    /// <param name="datasetName">The dataset name stored in the S-128 ElectronicProduct attributes.</param>
    /// <returns>The unique product with that dataset name, or <see langword="null"/> when no product exists.</returns>
    /// <exception cref="ProductMappingIntegrityException">Thrown when the same dataset name is used by multiple product specifications.</exception>
    public ElectronicProduct? ResolveByDatasetName(string datasetName) {
        var normalizedName = NormalizeId(datasetName);
        ElectronicProduct? match = null;
        foreach (var (identity, product) in _productsByIdentity) {
            if (identity.DatasetName != normalizedName)
                continue;
            if (match is not null)
                throw new ProductMappingIntegrityException($"Dataset '{datasetName}' is used by multiple S-128 ElectronicProducts with different product specifications.");
            match = product;
        }
        return match;
    }

    public static ElectronicProductMappingIndex Create(IEnumerable<ElectronicProductCatalogueEntry> entries) {
        var materialized = entries.ToArray();
        var productsByIdentity = new Dictionary<ProductIdentity, ElectronicProduct>();
        var identityByFeatureId = new Dictionary<string, ProductIdentity>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in materialized) {
            var identity = CreateIdentity(entry.Product);
            if (string.IsNullOrWhiteSpace(identity.DatasetName) || string.IsNullOrWhiteSpace(identity.ProductSpecification))
                continue;
            if (!productsByIdentity.TryAdd(identity, entry.Product))
                throw new ProductMappingIntegrityException($"Multiple S-128 ElectronicProduct rows use dataset '{entry.Product.datasetName}' and specification '{entry.Product.productSpecification?.name}'.");

            var featureId = NormalizeId(entry.FeatureId);
            if (string.IsNullOrWhiteSpace(featureId))
                continue;
            if (!identityByFeatureId.TryAdd(featureId, identity))
                throw new ProductMappingIntegrityException($"Multiple S-128 ElectronicProduct rows use feature ID '{entry.FeatureId}'.");
        }

        var relationships = new Dictionary<ProductIdentity, HashSet<ProductIdentity>>();
        foreach (var entry in materialized) {
            var source = CreateIdentity(entry.Product);
            if (!productsByIdentity.ContainsKey(source))
                continue;

            foreach (var targetFeatureId in ReadProductMappingTargets(entry.FeatureBindings)) {
                if (!identityByFeatureId.TryGetValue(targetFeatureId, out var target) || source == target)
                    continue;

                AddRelationship(relationships, source, target);
                AddRelationship(relationships, target, source);
            }
        }

        return new ElectronicProductMappingIndex(productsByIdentity, relationships);
    }

    public ElectronicProduct? Resolve(string datasetName, string productSpecification) {
        var exactIdentity = new ProductIdentity(NormalizeProductSpecification(productSpecification), NormalizeId(datasetName));
        if (_productsByIdentity.TryGetValue(exactIdentity, out var exact))
            return exact;

        var mapped = GetMapped(datasetName, productSpecification);
        return mapped.Count switch {
            0 => null,
            1 => mapped[0],
            _ => throw new ProductMappingIntegrityException($"Dataset '{datasetName}' maps to multiple {productSpecification} ElectronicProducts: {string.Join(", ", mapped.Select(product => product.datasetName))}.")
        };
    }

    /// <summary>Returns distinct mapped products of the requested specification in dataset-name order.</summary>
    /// <param name="datasetName">Dataset name of the source products.</param>
    /// <param name="productSpecification">Required specification of each mapped product.</param>
    /// <param name="sourceSpecification">Optional exact format of the source identity.</param>
    /// <returns>Products linked through S-128 ProductMapping feature bindings.</returns>
    public IReadOnlyList<ElectronicProduct> GetMapped(string datasetName, string productSpecification, string? sourceSpecification = null) {
        var normalizedName = NormalizeId(datasetName);
        var normalizedSpecification = NormalizeProductSpecification(productSpecification);
        var normalizedSource = NormalizeProductSpecification(sourceSpecification);
        var targets = new HashSet<ProductIdentity>();

        foreach (var (source, related) in _relationships) {
            if (source.DatasetName != normalizedName || sourceSpecification is not null && source.ProductSpecification != normalizedSource)
                continue;
            foreach (var target in related) {
                if (target.ProductSpecification == normalizedSpecification)
                    targets.Add(target);
            }
        }

        return targets.OrderBy(target => target.DatasetName, StringComparer.OrdinalIgnoreCase)
            .Select(target => _productsByIdentity[target]).ToArray();
    }

    /// <summary>Reads ProductMapping target IDs from flattened S-128 feature bindings.</summary>
    /// <param name="featureBindings">The stored featurebindings JSON for one ElectronicProduct row.</param>
    /// <returns>Normalized target IDs for ProductMapping associations to ElectronicProducts.</returns>
    private static IReadOnlyList<string> ReadProductMappingTargets(string? featureBindings) {
        if (string.IsNullOrWhiteSpace(featureBindings))
            return [];

        try {
            var properties = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(featureBindings);
            if (properties is null)
                return [];

            // The index reads association codes. Association attributes require one concrete type for the entire array.
            var metadata = properties
                .Where(property => !property.Key.Contains("].association.attributes", StringComparison.Ordinal))
                .ToDictionary();
            var unflattenedFeatureBindings = AttributeFlattenExtensions.UnflattenFeatureBindings(JsonSerializer.Serialize(metadata));
            return unflattenedFeatureBindings
                .Where(binding => binding?.association is { } association &&
                    string.Equals(binding.featureType, nameof(ElectronicProduct), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(association.S100FC_code, nameof(ProductMapping), StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(binding.featureId))
                .Select(binding => NormalizeId(binding.featureId))
                .ToArray();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException or OverflowException) {
            return [];
        }
    }

    private static void AddRelationship(Dictionary<ProductIdentity, HashSet<ProductIdentity>> relationships, ProductIdentity source, ProductIdentity target) {
        if (!relationships.TryGetValue(source, out var targets)) {
            targets = [];
            relationships[source] = targets;
        }
        targets.Add(target);
    }

    private static ProductIdentity CreateIdentity(ElectronicProduct product) => new(NormalizeProductSpecification(product.productSpecification?.name), NormalizeId(product.datasetName));
    private static string NormalizeId(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;
    private static string NormalizeProductSpecification(string? value) => value?.Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant() ?? string.Empty;
}
