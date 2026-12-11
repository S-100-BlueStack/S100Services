using ArcGisHost = ArcGIS.Core.Hosting.Host;
using ProductCatalogue.Scheduler.Execution.Bathymetry;

namespace TestProductCatalogueAPI.Manual;

/// <summary>Exercises the historical geometry comparison against the configured read-only ArcGIS services.</summary>
public sealed class BathymetricSurfaceChangeDetectorTests
{
    /// <summary>Reads both snapshots over one fixed UTC window and verifies that dataset identities are unique.</summary>
    [Fact]
    public async Task RunDetectorDirectly() {
        if (!System.Diagnostics.Debugger.IsAttached)
            return;

        using var dataManager = new BathyDataManager();
        await dataManager.RunOnStaAsync(() => ArcGisHost.Initialize(ArcGisHost.LicenseProductCode.ArcGISPro), CancellationToken.None);
        var through = DateTime.UtcNow;
        var detector = new BathymetricSurfaceChangeDetector(dataManager);
        var affected = await detector.DetectAsync(through.AddHours(-1), through, CancellationToken.None);
        Assert.Equal(affected.Count, affected.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
