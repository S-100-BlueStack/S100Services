using System.Collections.Immutable;

namespace DataCatalague.Api.Domain;

public sealed record PackageGeometrySummary(bool Present, int FeatureCount, int? PartCount, int? PositionCount,
    ImmutableArray<string> GeometryTypes);

public sealed record PackageGeometryGroupChange(string Field, string Mode, PackageGeometrySummary Before, PackageGeometrySummary After);

public sealed record PackageGeometryChange(ImmutableArray<PackageGeometryGroupChange> Groups)
{
    internal static readonly ImmutableArray<string> Fields = ["aoi", "detailedGeometry.points", "detailedGeometry.curves", "detailedGeometry.surfaces"];
    internal static readonly ImmutableArray<string> Types = ["point", "multipoint", "polyline", "polygon", "other"];

    internal bool IsValid() {
        if (this.Groups.IsDefaultOrEmpty || this.Groups.Length > Fields.Length) { return false; }
        var previous = -1;
        foreach (var group in this.Groups) {
            if (group is null || group.Field is null) { return false; }
            var index = Fields.IndexOf(group.Field);
            if (index <= previous || !Allows(index, group.Mode) || !ValidSummary(group.Before, index) ||
                !ValidSummary(group.After, index) || group.Mode == "clear" && (!group.Before.Present || group.After.Present) ||
                group.Mode == "restoreOriginal" && !group.Before.Present && !group.After.Present ||
                group.Mode is "replace" or "calculate" && (!group.After.Present || !ValidWrittenType(group.After, index))) { return false; }
            previous = index;
        }
        return true;
    }

    internal static bool Allows(int index, string? mode) =>
        mode is "replace" or "restoreOriginal" || (index == 0 ? mode == "calculate" : mode == "clear");

    private static bool ValidSummary(PackageGeometrySummary? summary, int field) {
        if (summary is null || summary.GeometryTypes.IsDefault) { return false; }
        if (!summary.Present) {
            return field != 0 && summary.FeatureCount == 0 && summary.PartCount == 0 &&
                summary.PositionCount == 0 && summary.GeometryTypes.IsEmpty;
        }
        if (summary.FeatureCount < 1 || field != 1 && summary.FeatureCount != 1 ||
            summary.PartCount is < 0 || summary.PositionCount < summary.FeatureCount ||
            summary.GeometryTypes.IsEmpty || summary.GeometryTypes.Length > summary.FeatureCount) { return false; }
        var previous = -1;
        foreach (var type in summary.GeometryTypes) {
            var index = Types.IndexOf(type);
            if (index <= previous) { return false; }
            previous = index;
        }
        var types = summary.GeometryTypes;
        if (types.All(type => type is "point" or "multipoint") && summary.PartCount is > 0) { return false; }
        if (types.Length == 1 && types[0] == "point" && summary.PositionCount is { } positions &&
            positions != summary.FeatureCount) { return false; }
        if (summary.PartCount is 0 && types.Any(type => type is "polyline" or "polygon")) { return false; }
        if (types.Length == 1 && summary.PartCount is { } parts && summary.PositionCount is { } positionsInParts) {
            var minimumPositionsPerPart = types[0] switch { "polyline" => 2, "polygon" => 4, _ => 0 };
            if (positionsInParts < (long)parts * minimumPositionsPerPart) { return false; }
        }
        return true;
    }

    private static bool ValidWrittenType(PackageGeometrySummary summary, int field) =>
        summary.GeometryTypes.All(type => field switch {
            1 => type is "point" or "multipoint",
            2 => type == "polyline",
            _ => type == "polygon",
        });
}
