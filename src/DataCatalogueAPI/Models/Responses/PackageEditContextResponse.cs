namespace DataCatalague.Api.Models.V1;

/// <summary>Original/current comparison for the selected Package stream snapshot.</summary>
/// <param name="EditRevision">Opaque expectedRevision for this Package snapshot, or null when unverifiable.</param>
/// <param name="EditableFields">Ordered editable field paths. An empty list means the snapshot is read-only.</param>
/// <param name="ReadOnlyReason">Null when editable, otherwise discarded, unsupportedCategory or originalUnavailable.</param>
/// <param name="Original">Retained creation evidence, or null if unavailable.</param>
/// <param name="ModifiedFields">Ordered differing field paths, or null if comparison is unavailable.</param>
public sealed record PackageEditContextResponse(
    string? EditRevision, IReadOnlyList<string> EditableFields, string? ReadOnlyReason,
    PackageOriginalResponse? Original, IReadOnlyList<string>? ModifiedFields)
{
    public string ComparisonScope => "metadataAndSeverity";
}

/// <summary>Original Package values established by creation or import.</summary>
/// <param name="MetaData">Original raw metadata fields. Null field values are preserved.</param>
/// <param name="Severity">Exact JSON uint64 from the creation batch when available.</param>
/// <param name="SeverityAvailable">Whether the creation batch established the original severity.</param>
/// <param name="FileName">Original source name, with the same legacy reference filename redaction as Package detail.</param>
/// <param name="AbsoluteUri">Original source reference, using the same redaction as Package detail.</param>
/// <param name="CreatedAtUtc">UTC timestamp of the original creation event.</param>
public sealed record PackageOriginalResponse(
    PackageOriginalMetadataResponse MetaData, ulong? Severity, bool SeverityAvailable,
    string FileName, string? AbsoluteUri, DateTimeOffset CreatedAtUtc);

public sealed record PackageOriginalMetadataResponse(string? Title, string? Type, string? Source, string? RefId);
