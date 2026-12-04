using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using DataCatalague.Api.Domain;

namespace DataCatalague.Api.Models.V1;

/// <summary>A conditional edit of current catalogue metadata, severity, or both.</summary>
public sealed class PackageEditRequest
{
    /// <summary>Required opaque token from editContext.editRevision.</summary>
    [StringLength(64, MinimumLength = 64)]
    public required string ExpectedRevision { get; init; }

    /// <summary>Optional sparse object containing only the supplied text fields.</summary>
    public PackageEditMetadataRequest MetaData { get; init; } = new();

    /// <summary>Exact JSON uint64 integer. Omit to preserve current severity. Explicit null is invalid.</summary>
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public ulong Severity { get => SeverityChange.GetValueOrDefault(); init => SeverityChange = value; }

    internal ulong? SeverityChange { get; init; }
}

/// <summary>Omitted fields are preserved. GeneralSubmission accepts explicit null to clear a text field.</summary>
public sealed class PackageEditMetadataRequest
{
    internal Dictionary<string, string?> Changes { get; } = new(StringComparer.Ordinal);

    /// <summary>Local catalogue label, up to 512 UTF-16 code units. Required to be nonblank if changed on an imported category.</summary>
    [StringLength(512)]
    public string? Title { get => Changes.GetValueOrDefault(PackageMetadataEdit.Title); init => Changes.Add(PackageMetadataEdit.Title, value); }

    /// <summary>Local type, up to 128 UTF-16 code units. GeneralSubmission only.</summary>
    [StringLength(128)]
    public string? Type { get => Changes.GetValueOrDefault(PackageMetadataEdit.Type); init => Changes.Add(PackageMetadataEdit.Type, value); }

    /// <summary>Local source label, up to 512 UTF-16 code units. GeneralSubmission only.</summary>
    [StringLength(512)]
    public string? Source { get => Changes.GetValueOrDefault(PackageMetadataEdit.Source); init => Changes.Add(PackageMetadataEdit.Source, value); }

    /// <summary>Local reference identifier, up to 256 UTF-16 code units. GeneralSubmission only.</summary>
    [StringLength(256)]
    public string? RefId { get => Changes.GetValueOrDefault(PackageMetadataEdit.RefId); init => Changes.Add(PackageMetadataEdit.RefId, value); }
}
