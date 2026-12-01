using System.Globalization;
using System.Text.Json;
using ProductCatalogueAPI.Data.Models;
using S100FC.ProductCatalogue;
using S100FC.YAML;
using S100FC;

namespace ProductCatalogueAPI.Services.Detection;

/// <summary>Provides the change paths, local work date, and YAML shared by the ENC package scan.</summary>
internal static class EncChangeSummary
{
    /// <summary>Reports net changes using the source reader's shared comparison rules.</summary>
    internal static IReadOnlyCollection<string> GetObservedAttributePaths(ArchiveRow row) => EncArchiveChanges.GetObservedAttributePaths(row);

    /// <summary>Uses the local production work date when labeling the shared summary.</summary>
    internal static DateOnly GetCopenhagenDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), GetCopenhagenTimeZone()));

    /// <summary>Starts the initial scan at local midnight rather than at UTC midnight.</summary>
    internal static DateTime GetCopenhagenDayStartUtc(DateTime utc) {
        var timeZone = GetCopenhagenTimeZone();
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), timeZone));
        return TimeZoneInfo.ConvertTimeToUtc(localDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), timeZone);
    }

    private static TimeZoneInfo GetCopenhagenTimeZone() {
        try {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        }
        catch (TimeZoneNotFoundException) {
            return TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
        }
    }

    /// <summary>Serializes the changes in one source scan without a separate product-track summary.</summary>
    internal static string Serialize(string datasetName, ProductSpecification productSpecification, DateOnly workDate, DateTime firstDetectedAtUtc, DateTime lastDetectedAtUtc, IEnumerable<ProductChange> changes) {
        var observedChanges = changes.Distinct().OrderBy(change => change.FeatureId, StringComparer.Ordinal)
            .ThenBy(change => change.AttributePath, StringComparer.Ordinal).ToArray();
        if (observedChanges.Length == 0)
            throw new InvalidOperationException("An ENC package requires at least one archive change.");
        foreach (var instant in observedChanges.Select(change => change.DetectedAtUtc).Append(firstDetectedAtUtc).Append(lastDetectedAtUtc)) {
            if (instant.Kind != DateTimeKind.Utc)
                throw new InvalidOperationException("ENC summary UTC fields require normalized UTC timestamps.");
        }
        var lines = new List<string> {
            $"datasetName: {Quote(datasetName)}",
            $"productSpecification: {productSpecification}",
            $"workDate: {workDate:yyyy-MM-dd}",
            $"firstDetectedAtUtc: {firstDetectedAtUtc:O}",
            $"lastDetectedAtUtc: {lastDetectedAtUtc:O}",
            $"latestArchiveEditUtc: {observedChanges.Max(change => change.DetectedAtUtc):O}",
            "changes:"
        };

        foreach (var change in observedChanges) {
            lines.Add($"  - featureId: {change.FeatureId}");
            lines.Add($"    featureCode: {Quote(change.FeatureCode)}");
            lines.Add($"    attribute: {Quote(change.AttributePath)}");
            lines.Add($"    deleted: {change.Deleted.ToString().ToLowerInvariant()}");
            lines.Add($"    detectedAtUtc: {change.DetectedAtUtc:O}");
        }
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>Records a manual snapshot without inventing an archive edit when import exclusion leaves no changes.</summary>
    /// <param name="datasetName">The S-101 source identifying the paired package.</param>
    /// <param name="scanFromUtc">The effective UTC comparison boundary after import exclusion.</param>
    /// <param name="snapshotUtc">The UTC snapshot request time.</param>
    /// <param name="changes">Only archive changes after the comparison boundary.</param>
    /// <returns>The ordinary change summary, or an explicitly empty manual summary.</returns>
    internal static string SerializeManual(string datasetName, DateTime scanFromUtc, DateTime snapshotUtc, IReadOnlyCollection<ProductChange> changes) {
        if (changes.Count > 0)
            return Serialize(datasetName, ProductSpecification.S101, GetCopenhagenDate(snapshotUtc), scanFromUtc, snapshotUtc, changes);
        if (scanFromUtc.Kind != DateTimeKind.Utc || snapshotUtc.Kind != DateTimeKind.Utc)
            throw new InvalidOperationException("Manual ENC summary timestamps require normalized UTC instants.");
        return string.Join(Environment.NewLine, new[] {
            $"datasetName: {Quote(datasetName)}", "productSpecification: S101",
            $"workDate: {GetCopenhagenDate(snapshotUtc):yyyy-MM-dd}",
            $"firstDetectedAtUtc: {scanFromUtc:O}", $"lastDetectedAtUtc: {snapshotUtc:O}",
            "latestArchiveEditUtc: null", "changes: []", string.Empty
        });
    }

    /// <summary>Reads the archive clock recorded with a package, including summaries made before the explicit header existed.</summary>
    internal static DateTime GetLatestArchiveEditUtc(string summaryYaml) {
        DateTime? latest = null;
        foreach (var line in summaryYaml.Split('\n')) {
            var value = line.StartsWith("latestArchiveEditUtc: ", StringComparison.Ordinal)
                ? line["latestArchiveEditUtc: ".Length..].Trim()
                : line.StartsWith("    detectedAtUtc: ", StringComparison.Ordinal)
                    ? line["    detectedAtUtc: ".Length..].Trim()
                    : null;
            if (value is null)
                continue;
            if (!DateTime.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                throw new InvalidOperationException("An ENC package has an invalid archive timestamp in its change summary; its candidates were preserved.");
            var utc = parsed.Kind switch {
                DateTimeKind.Local => parsed.ToUniversalTime(),
                DateTimeKind.Unspecified => DateTime.SpecifyKind(parsed, DateTimeKind.Utc),
                _ => parsed
            };
            if (!latest.HasValue || utc > latest.Value)
                latest = utc;
        }
        return latest ?? throw new InvalidOperationException("An ENC package has no archive timestamp in its change summary; its candidates were preserved.");
    }

    private static string Quote(string value) => $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
}
