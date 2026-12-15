using System.Security.Cryptography;

namespace ProductCatalogueAPI.Data.Models;

/// <summary>
/// Identifies whether a candidate advances an edition or an update number.
/// </summary>
public enum ExportRevisionType
{
    /// <summary>Creates the next edition and resets the update number to zero.</summary>
    NewEdition,

    /// <summary>Creates the next update within the current edition.</summary>
    Update
}

/// <summary>
/// Represents the authoritative SQL workflow row for one product specification.
/// </summary>
public sealed class ProductExportTrackRecord
{
    /// <summary>Gets or sets the stable track identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the dataset name.</summary>
    public string DatasetName { get; set; } = string.Empty;

    /// <summary>Gets or sets the independently versioned product specification.</summary>
    public ProductSpecification ProductSpecification { get; set; }

    /// <summary>Gets or sets the engine assigned to this track.</summary>
    public ExportEngineKind Engine { get; set; }

    /// <summary>Gets or sets the current workflow state.</summary>
    public ProductState State { get; set; }

    /// <summary>Gets or sets the edition known to be publicly distributed.</summary>
    public int PublishedEdition { get; set; }

    /// <summary>Highest candidate edition retired by an operator's failed-package acknowledgement; never a published version.</summary>
    public int? AcknowledgedEdition { get; set; }

    /// <summary>Next new edition, above both the published version and every acknowledged failed candidate.</summary>
    public int NextNewEdition => checked(Math.Max(PublishedEdition, AcknowledgedEdition ?? 0) + 1);

    /// <summary>Gets or sets the update known to be publicly distributed.</summary>
    public int PublishedUpdate { get; set; }

    /// <summary>Gets or sets the unverified candidate edition, when one exists.</summary>
    public int? CandidateEdition { get; set; }

    /// <summary>Gets or sets the unverified candidate update, when one exists.</summary>
    public int? CandidateUpdate { get; set; }

    /// <summary>Gets or sets the workflow state that existed immediately before the current candidate started.</summary>
    public ProductState? CandidatePreviousState { get; set; }

    /// <summary>Gets or sets the last UTC workflow update time.</summary>
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Gets or sets the latest user-safe failure code recorded for this track.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>Gets or sets the latest user-safe failure message recorded for this track.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Gets or sets whether a persisted manual hold is active for this track.</summary>
    public bool IsManuallyFrozen { get; set; }

    /// <summary>Unfinished work for this track or its active package.</summary>
    public bool HasActiveWork { get; set; }
    /// <summary>Whether a held execution still has a live lease.</summary>
    public bool HasLiveExecutionLease { get; set; }
    /// <summary>Latest persisted revision, used only for eligibility and internal execution.</summary>
    public Guid? LatestRevisionId { get; set; }
    /// <summary>Whether the exact latest revision owns a compiled exchange set.</summary>
    public bool HasExchangeSet { get; set; }
    /// <summary>Whether the exact S-102 revision has API-verified evidence bound to its stored exchange set and report.</summary>
    public bool HasVerifiedBathymetricValidation { get; set; }
    /// <summary>Whether delivery evidence protects the current candidate from a new handoff or discard.</summary>
    public bool HasProtectedDelivery { get; set; }
    /// <summary>Exact current revision has a confirmed handoff awaiting a decision.</summary>
    public bool HasDeliveredEvidence { get; set; }
    /// <summary>Exact current revision has a recorded acceptance.</summary>
    public bool HasAcceptedEvidence { get; set; }
    /// <summary>Latest catalogue attempt for the current accepted revision only.</summary>
    public ProductCatalogue.Contracts.ScheduledJobState? CatalogueJobState { get; set; }
    /// <summary>Mode of the confirmed current handoff or acceptance, if any.</summary>
    public ProductCatalogue.Contracts.SendToIcEncMode? ConfirmedDeliveryMode { get; set; }
    /// <summary>Delivery evidence blocks discard unless it is the current terminal rejection.</summary>
    public bool HasProtectedDiscardDelivery { get; set; }
}

/// <summary>
/// Describes one observed change that contributes to a daily YAML summary.
/// </summary>
public sealed record ProductChange(
    string FeatureId,
    string FeatureCode,
    string AttributePath,
    DateTime DetectedAtUtc,
    bool Deleted = false);

/// <summary>
/// Carries an immutable candidate revision into the workflow repository.
/// </summary>
public sealed record ProductRevisionWrite(
    Guid TrackId,
    ExportRevisionType RevisionType,
    int Edition,
    int Update,
    string DatasetYaml,
    string? ChangeSummaryYaml,
    string? CreatedBy,
    DateTime CreatedAtUtc);

/// <summary>
/// Carries a typed artifact into durable SQL storage.
/// </summary>
public sealed record ProductArtifactWrite(
    Guid TrackId,
    Guid? RevisionId,
    ProductArtifactKind Kind,
    string FileName,
    string MediaType,
    byte[] Content,
    DateTime CreatedAtUtc,
    string? MetadataJson = null)
{
    /// <summary>Computes the SHA-256 digest persisted with this artifact.</summary>
    /// <returns>The 32-byte SHA-256 digest of <see cref="Content"/>.</returns>
    public byte[] ComputeSha256() => SHA256.HashData(Content);
}

/// <summary>Describes a downloadable diagnostic artifact without loading its content.</summary>
public sealed record ProductArtifactReference(Guid Id, Guid TrackId, ProductArtifactKind Kind, string FileName, string MediaType, DateTime CreatedAtUtc, Guid? RevisionId = null);

/// <summary>Contains one diagnostic artifact after dataset ownership has been verified.</summary>
public sealed record ProductArtifactContent(Guid Id, string FileName, string MediaType, byte[] Content);
