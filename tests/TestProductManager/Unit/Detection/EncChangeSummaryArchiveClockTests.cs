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

        var recordedArchiveUtc = EncChangeSummary.GetLatestArchiveEditUtc(summary);
        Assert.Equal(archiveUtc, recordedArchiveUtc);
        // YAML quoting and GUID braces do not change the feature identity being verified.
        var featureIdLine = Assert.Single(summary.Split('\n'), line =>
            line.TrimStart(' ', '\t', '-').StartsWith("featureId:", StringComparison.Ordinal));
        var serializedFeatureId = featureIdLine[(featureIdLine.IndexOf(':') + 1)..].Trim().Trim('"', '\'');
        Assert.Equal(featureId, Guid.Parse(serializedFeatureId));
    }

    [Fact]
    public void ExistingPackageSummaryCanSupplyTheArchiveBaseline() {
        const string legacySummary = "firstDetectedAtUtc: 2026-10-06T11:01:22.0000000Z\nchanges:\n" +
            "  - featureId: \"feature-1\"\n    detectedAtUtc: 2026-10-06T11:24:17.0000000Z\n";

        Assert.Equal(new DateTime(2026, 10, 6, 11, 24, 17, DateTimeKind.Utc), EncChangeSummary.GetLatestArchiveEditUtc(legacySummary));
        Assert.Throws<InvalidOperationException>(() => EncChangeSummary.GetLatestArchiveEditUtc("changes:\n"));
    }

}
