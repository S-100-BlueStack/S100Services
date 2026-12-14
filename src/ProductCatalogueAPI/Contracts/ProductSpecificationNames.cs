using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Contracts;

/// <summary>Defines the public spelling of IHO Product Specifications.</summary>
public static class ProductSpecificationNames
{
    /// <summary>IHO S-57 exchange standard.</summary>
    public const string S57 = "S-57";
    /// <summary>IHO S-101 Electronic Navigational Chart specification.</summary>
    public const string S101 = "S-101";
    /// <summary>IHO S-102 Bathymetric Surface specification.</summary>
    public const string S102 = "S-102";
    /// <summary>IHO S-122 Marine Protected Areas specification.</summary>
    public const string S122 = "S-122";

    /// <summary>Formats a managed specification for the HTTP API.</summary>
    /// <param name="specification">The internal workflow identity.</param>
    /// <returns>The hyphenated IHO designation.</returns>
    public static string Format(ProductSpecification specification) => specification switch {
        ProductSpecification.S57 => S57,
        ProductSpecification.S101 => S101,
        ProductSpecification.S102 => S102,
        ProductSpecification.S122 => S122,
        _ => throw new ArgumentOutOfRangeException(nameof(specification), specification, null)
    };

    /// <summary>Normalizes recorded specification labels while preserving unknown historical values.</summary>
    /// <param name="value">A stored specification name.</param>
    /// <returns>The hyphenated name when recognized, or the original label.</returns>
    public static string Format(string value) =>
        TryParse(value, out var specification) && specification.HasValue ? Format(specification.Value)
            : string.Equals(value, "S128", StringComparison.OrdinalIgnoreCase) ? "S-128" : value;

    /// <summary>Parses an API specification. The previous compact spelling remains accepted.</summary>
    /// <param name="value">Query or body value. Null leaves the selection unspecified.</param>
    /// <param name="specification">Normalized workflow identity for a recognized value.</param>
    /// <param name="fromCatalogue">Whether to accept the historical S-128 label for an S-101 catalogue product.</param>
    /// <returns>Whether the value is omitted or represents a recognized specification.</returns>
    public static bool TryParse(string? value, out ProductSpecification? specification, bool fromCatalogue = false) {
        specification = value?.Trim().ToUpperInvariant() switch {
            S57 or "S57" => ProductSpecification.S57,
            S101 or "S101" => ProductSpecification.S101,
            S102 or "S102" => ProductSpecification.S102,
            S122 or "S122" => ProductSpecification.S122,
            "S-128" or "S128" when fromCatalogue => ProductSpecification.S101,
            _ => null
        };
        return value is null || specification.HasValue;
    }
}
