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

    /// <summary>Render the compact compiler name using the canonical nautical designation.</summary>
    public static string Format(string value) => value switch {
        "S57" => S57, "S101" => S101, "S102" => S102, "S122" => S122, _ => value
    };
}
