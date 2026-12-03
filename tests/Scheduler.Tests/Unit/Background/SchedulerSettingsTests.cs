using Microsoft.Extensions.Configuration;
using ProductCatalogue.Scheduler;

namespace TestProductCatalogueAPI.Unit.Background;

/// <summary>Checks that an idle service has no enabled execution prerequisites.</summary>
public sealed class SchedulerSettingsTests
{
    /// <summary>Allows a queued catalogue read to complete without the former ten-second default timeout.</summary>
    [Fact]
    public void DefaultRequestTimeoutAllowsCatalogueVerification() {
        var configuration = new ConfigurationManager();
        Assert.Equal(30, SchedulerSettings.Read(configuration, isDevelopment: false).RequestTimeoutSeconds);
        configuration["Scheduler:RequestTimeoutSeconds"] = "10";
        Assert.Equal(10, SchedulerSettings.Read(configuration, isDevelopment: false).RequestTimeoutSeconds);
    }

    /// <summary>Configuration can be loaded on a disabled deployment before API credentials or URL are available.</summary>
    [Fact]
    public void DisabledServiceNeedsNoApiUrl() {
        var settings = SchedulerSettings.Read(new ConfigurationManager(), isDevelopment: false);
        Assert.False(settings.EncExecutionEnabled);
        Assert.False(settings.HasCapabilities);
    }
}
