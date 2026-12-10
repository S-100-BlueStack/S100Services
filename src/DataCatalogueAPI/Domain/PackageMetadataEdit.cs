using DataCatalague.Api.Domain.Events;

namespace DataCatalague.Api.Domain;

internal static class PackageMetadataEdit
{
    internal const string Title = "metaData.title";
    internal const string Type = "metaData.type";
    internal const string Source = "metaData.source";
    internal const string RefId = "metaData.refId";
    internal const string Severity = "severity";

    internal static IReadOnlyList<string> Fields { get; } = [Title, Type, Source, RefId, Severity];
    internal static IReadOnlyList<string> ImportedFields { get; } = [Title, Severity];

    internal static string? Value(PackageMetaData? metadata, string field) => field switch {
        Title => metadata?.Title,
        Type => metadata?.Type,
        Source => metadata?.Source,
        RefId => metadata?.RefId,
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    internal static PackageMetaData Apply(PackageMetaData? metadata, PackagesEvents.V1.MetadataUpdated updated) {
        var current = metadata ?? new PackageMetaData(null, null, null, null, null, CreatedUTC: null);
        var changes = updated.Changes;
        return current with {
            Title = changes.GetValueOrDefault(Title, current.Title),
            Type = changes.GetValueOrDefault(Type, current.Type),
            Source = changes.GetValueOrDefault(Source, current.Source),
            RefId = changes.GetValueOrDefault(RefId, current.RefId),
        };
    }

    internal static string? ReadOnlyReason(PackageState state, bool originalAvailable) {
        if (state.IsDiscarded) { return "discarded"; }
        if (state.Category?.Value is not ("GeneralSubmission" or "NoticeToMariners" or "MarineAggregateExtraction"
            or "WorkZone" or "ENC" or "Landdata" or "CoastAndRock")) { return "unsupportedCategory"; }
        return originalAvailable ? null : "originalUnavailable";
    }
}
