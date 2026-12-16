using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Detection;

namespace TestProductCatalogueAPI.Unit.Detection;

public sealed class EncChangeSummaryArchiveClockTests
{
    [Fact]
    public void ArchivedEditOrderDoesNotDependOnTheWorkerClock() {
        var workerUtc = new DateTime(2026, 10, 6, 11, 1, 22, DateTimeKind.Utc);
        var archiveUtc = new DateTime(2026, 10, 6, 11, 24, 17, DateTimeKind.Utc);
        var featureId = Guid.Parse("b51808c6-3a80-4b4a-bcd2-09619e648c7c");
        var summary = EncChangeSummary.Serialize("101DK001NORSO", ProductSpecification.S101, new DateOnly(2026, 10, 6), workerUtc.AddMinutes(-1), workerUtc,
            [new ProductChange(featureId.ToString("B"), "LandArea", "attributes.featureName", archiveUtc, false)]);

        Assert.Contains($"latestArchiveEditUtc: {archiveUtc:O}", summary);
        // YAML quoting and GUID braces do not change the feature identity being verified.
        var featureIdLine = Assert.Single(summary.Split('\n'), line =>
            line.TrimStart(' ', '\t', '-').StartsWith("featureId:", StringComparison.Ordinal));
        var serializedFeatureId = featureIdLine[(featureIdLine.IndexOf(':') + 1)..].Trim().Trim('"', '\'');
        Assert.Equal(featureId, Guid.Parse(serializedFeatureId));
    }

}
