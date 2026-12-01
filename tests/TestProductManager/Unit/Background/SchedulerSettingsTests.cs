using Microsoft.Extensions.Configuration;
using ProductCatalogue.Scheduler;

namespace TestProductCatalogueAPI.Unit.Background;

/// <summary>Checks that an idle service has no enabled execution prerequisites.</summary>
public sealed class SchedulerSettingsTests
{
    /// <summary>Configuration can be loaded on a disabled deployment before API credentials or URL are available.</summary>
    [Fact]
    public void DisabledServiceNeedsNoApiUrl() {
        var settings = SchedulerSettings.Read(new ConfigurationManager(), isDevelopment: false);
        Assert.False(settings.EncExecutionEnabled);
        Assert.False(settings.BathymetricDetectionEnabled);
    }
}
