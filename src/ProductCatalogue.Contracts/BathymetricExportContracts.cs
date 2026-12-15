using System.Text.Json.Serialization;

namespace ProductCatalogue.Contracts;

/// <summary>Identifies the current workflow state for an externally generated product.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExternalProductExportStatus>))]
public enum ExternalProductExportStatus
{
    /// <summary>No export has been reported for the catalogue dataset.</summary>
    Idle = 0,
    /// <summary>The producer is exporting the dataset.</summary>
    Exporting = 1,
    /// <summary>The producer completed the export with a failed validation result.</summary>
    Error = 2,
    /// <summary>The export has a validated exchange set available to submit.</summary>
    ReadyForDistribution = 3,
    /// <summary>The delivery worker has reserved the current export for a submission attempt.</summary>
    Sending = 4,
    /// <summary>The exchange set was handed off to IC-ENC, or the handoff was simulated.</summary>
    Submitted = 5,
    /// <summary>The transfer outcome needs reconciliation before another export or send.</summary>
    DeliveryNeedsReview = 6,
    /// <summary>Source changes are recorded and the dataset is waiting for export.</summary>
    ChangesDetected = 7,
    /// <summary>An operator has put the dataset on hold.</summary>
    Hold = 8,
    /// <summary>The distributor accepted the exact candidate; authoritative registration is incomplete.</summary>
    AcceptedForDistribution = 9,
    /// <summary>Acceptance is preserved but registration requires recovery or reconciliation.</summary>
    RegistrationFailed = 10,
    /// <summary>The candidate lacks trusted technical validation evidence.</summary>
    ValidationNeedsReview = 11,
    /// <summary>Produced and awaiting validation.</summary>
    Exported = 12,
    /// <summary>Technical validation is in progress.</summary>
    Validating = 13
}

/// <summary>Reports an external product export without returning binary artifacts.</summary>
/// <param name="DatasetName">Canonical S-128 dataset name.</param>
/// <param name="ExportId">Identifier of the export, or null before the first report.</param>
/// <param name="Edition">Reserved edition for this export, if known.</param>
/// <param name="Status">Current state of the dataset.</param>
/// <param name="UpdatedAtUtc">Last persisted workflow update in UTC.</param>
/// <param name="ValidationArtifactId">Optional VLD identifier for the existing validation artifact download endpoint.</param>
/// <param name="DeliveryId">Identifier of the active IC-ENC handoff, if any.</param>
/// <param name="DeliveryMode">Delivery mode recorded when a submission attempt began.</param>
public sealed record ExternalProductExportResponse(string DatasetName, Guid? ExportId, int? Edition, ExternalProductExportStatus Status,
    DateTime? UpdatedAtUtc, Guid? ValidationArtifactId, Guid? DeliveryId, SendToIcEncMode? DeliveryMode)
{
    /// <summary>Underlying track state independent of holds and delivery diagnostics.</summary>
    public string? Lifecycle { get; init; }
    /// <summary>Operator commands scoped to this standalone dataset.</summary>
    public ProductAction[] AvailableActions { get; init; } = [];
    /// <summary>Echo in X-Action-Snapshot when publishing, discarding, validating or cataloguing this candidate.</summary>
    public string? ActionSnapshot { get; init; }
    /// <summary>A durable source observation exists; it may already be included in the active production attempt.</summary>
    public bool HasPendingObservation { get; init; }
    /// <summary>Independent operator hold, even when another lifecycle status is shown.</summary>
    public bool Held { get; init; }
    /// <summary>Persisted handoff state, independent of production and registration.</summary>
    public string? DeliveryStatus { get; init; }
}

/// <summary>Identifies whether IC-ENC delivery is disabled, simulated or live.</summary>
public enum SendToIcEncMode
{
    /// <summary>No delivery is permitted.</summary>
    Disabled = 0,
    /// <summary>Development-only handoff with synthetic acceptance and no provider contact.</summary>
    Simulation = 1,
    /// <summary>Delivery can contact the configured IC-ENC provider.</summary>
    Live = 2
}
