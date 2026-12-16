using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Options;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Use the same configured profile for operator projections, command admission and worker verification.</summary>
internal static class DeliveryProfiles
{
    internal static SendToIcEncMode ModeFor(this IOptionsMonitor<SendToIcEncOptions> profiles, PackageSnapshot package) =>
        (package.Bathymetric ? profiles.Get(SendToIcEncOptions.BathymetricSectionName) : profiles.CurrentValue).Mode;
}
