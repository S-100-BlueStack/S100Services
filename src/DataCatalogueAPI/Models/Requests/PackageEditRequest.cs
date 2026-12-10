using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using DataCatalague.Api.Domain;

namespace DataCatalague.Api.Models.V1;

/// <summary>A conditional edit of current catalogue metadata, severity and opt-in GeneralSubmission descriptions.</summary>
public sealed class PackageEditRequest
{
    public PackageEditRequest() { }

    internal PackageEditRequest(IReadOnlyList<PackageDescriptionEditEntryRequest>? descriptions) {
        this._descriptions = descriptions;
        this.HasDescriptions = descriptions is not null;
    }

    /// <summary>Required opaque token from editContext.editRevision.</summary>
    [StringLength(64, MinimumLength = 64)]
    public required string ExpectedRevision { get; init; }

    /// <summary>Optional sparse object containing only the supplied text fields.</summary>
    public PackageEditMetadataRequest MetaData { get; init; } = new();

    /// <summary>Exact JSON uint64 integer. Omit to preserve current severity. Explicit null is invalid.</summary>
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public ulong Severity { get => SeverityChange.GetValueOrDefault(); init => SeverityChange = value; }

    /// <summary>Version 2 only. The complete ordered desired list, up to 16 entries. Omit to preserve, use an empty array to clear. Null is invalid.</summary>
    [MaxLength(PackageDescriptionEdit.MaximumEntries)]
    public IReadOnlyList<PackageDescriptionEditEntryRequest>? Descriptions {
        get => this._descriptions;
        init { this._descriptions = value; this.HasDescriptions = true; }
    }

    private readonly IReadOnlyList<PackageDescriptionEditEntryRequest>? _descriptions;
    internal bool HasDescriptions { get; private init; }
    internal ulong? SeverityChange { get; init; }
    internal int ContractVersion { get; init; } = 1;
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

/// <summary>A retained current entry with optional replacements, an original entry restored exactly, or a new language/text pair.</summary>
public sealed class PackageDescriptionEditEntryRequest
{
    /// <summary>Optional zero-based JSON integer into the current revision. May be used with language or text.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement CurrentIndex { get; init; }

    /// <summary>Optional zero-based JSON integer into the creation snapshot. Must appear alone.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement OriginalIndex { get; init; }

    /// <summary>Omit on a currentIndex to retain its language. Explicit null clears it. Maximum 64 UTF-16 code units.</summary>
    [StringLength(64)]
    public string? Language {
        get => this._language;
        init { this._language = value; this.HasLanguage = true; }
    }

    /// <summary>Plain text, 1 to 4096 UTF-16 code units. Omit on a currentIndex to retain its original content. Null is invalid.</summary>
    [StringLength(4096, MinimumLength = 1)]
    public string? Text {
        get => this._text;
        init { this._text = value; this.HasText = true; }
    }

    private readonly string? _language;
    private readonly string? _text;
    internal bool HasLanguage { get; private init; }
    internal bool HasText { get; private init; }
}
