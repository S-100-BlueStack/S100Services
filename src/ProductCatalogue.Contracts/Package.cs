using System.Text.Json.Serialization;

namespace ProductCatalogue.Contracts;

/// <summary>Operational progress shared by every specification. Hold and execution outcomes are independent.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LifecycleStatus>))]
public enum LifecycleStatus
{
    /// <summary>No outstanding production work.</summary>
    Idle,
    /// <summary>An observation awaits export.</summary>
    ChangesDetected,
    /// <summary>A source or compiler job is active.</summary>
    Exporting,
    /// <summary>Compiled output awaits technical validation.</summary>
    Exported,
    /// <summary>Technical validation is running.</summary>
    Validating,
    /// <summary>Required production checks succeeded.</summary>
    ReadyForDistribution,
    /// <summary>Transfer or provider confirmation remains outstanding.</summary>
    InTransit,
    /// <summary>Exact accepted delivery is protected until registration.</summary>
    AcceptedForDistribution,
    /// <summary>The authoritative application is queued or running.</summary>
    Cataloguing,
    /// <summary>Recovery or operator review is necessary.</summary>
    Error,
    /// <summary>The distributor rejected the delivered candidate.</summary>
    Rejected
}

/// <summary>Commands currently available on a package.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PackageAction>))]
public enum PackageAction
{
    /// <summary>Suspend new production while retaining pending observations.</summary>
    Hold,
    /// <summary>Remove the package hold.</summary>
    Release,
    /// <summary>Retire only unprotected work.</summary>
    Discard,
    /// <summary>Reserve eligible members from a common observation.</summary>
    Export,
    /// <summary>Enqueue technical validation for an eligible candidate.</summary>
    Validate,
    /// <summary>Transfer only eligible members.</summary>
    Publish,
    /// <summary>Record a delivery decision or close a rejected package.</summary>
    Acknowledge,
    /// <summary>Enqueue registration for accepted candidates.</summary>
    CatalogueDataset
}

/// <summary>Reason a candidate ceased to be current. A failed operation may still be recoverable.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CandidateOutcome>))]
public enum CandidateOutcome
{
    /// <summary>Retired by an operator.</summary>
    Discarded,
    /// <summary>Replaced by a later attempt.</summary>
    Superseded,
    /// <summary>The distributor rejected the delivered candidate.</summary>
    Rejected,
    /// <summary>Confirmed in the authoritative catalogue.</summary>
    Catalogued,
    /// <summary>Completed without advancing published versions.</summary>
    Simulated,
    /// <summary>Closed because another product in the same package was rejected; the individual delivery decision is retained.</summary>
    PackageRejected
}

/// <summary>Transfer progress, distinct from an operator's verified acceptance decision.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DeliveryState>))]
public enum DeliveryState
{
    /// <summary>Reserved for one handoff.</summary>
    Reserved,
    /// <summary>Provider intake requires reconciliation.</summary>
    Uncertain,
    /// <summary>Absence was confirmed or handoff was never prepared.</summary>
    Absent,
    /// <summary>Transport succeeded. Acceptance is separate.</summary>
    Delivered
}

/// <summary>Decision on one exact transfer, recorded separately from transport success.</summary>
[JsonConverter(typeof(DeliveryDecisionConverter))]
public enum DeliveryDecision
{
    /// <summary>Provider approved the exact delivered attempt.</summary>
    Accepted,
    /// <summary>The distributor rejected the delivered candidate.</summary>
    Rejected
}

/// <summary>Provider approval must be an explicit named decision. Numeric enum values are unsafe at this boundary.</summary>
public sealed class DeliveryDecisionConverter() : JsonStringEnumConverter<DeliveryDecision>(allowIntegerValues: false);

/// <summary>Durable coordination identity with derived progress and available actions.</summary>
public sealed record Package(Guid PackageId, string PackageName, LifecycleStatus Status, bool Held, bool CatalogueConflict,
    bool HasPendingObservation, string DistributionMode, PackageAction[] AvailableActions, Product[] Products);

/// <summary>Permanent nautical identity. Published versions advance only after authoritative observation.</summary>
public sealed record Product(Guid ProductId, string DatasetName, string ProductSpecification, int PublishedEdition, int PublishedUpdate,
    LifecycleStatus Status, Candidate? CurrentCandidate);

/// <summary>Immutable reservation with the source cutoff, latest technical result and exact transfer evidence.</summary>
public sealed record Candidate(Guid CandidateId, Guid ProductId, Guid PackageId, Guid? SnapshotId, int BaseEdition, int BaseUpdate,
    int Edition, int Update, DateTimeOffset SourceThroughUtc, LifecycleStatus Status, bool? ValidationPassed, CandidateOutcome? Outcome, CandidateDelivery[] Deliveries);

/// <summary>Delivery evidence is never inferred from an edition number or the current profile.</summary>
public sealed record CandidateDelivery(Guid DeliveryId, Guid CandidateId, Guid JobId, string Mode, DeliveryState State,
    DeliveryDecision? Decision, DateTimeOffset ReservedAtUtc, DateTimeOffset? CompletedAtUtc, DateTimeOffset? AcknowledgedAtUtc,
    string? EvidenceReference, string? NoticeReference, string? Reason);

/// <summary>Exact immutable file identity and SHA-256 digest.</summary>
public sealed record CandidateArtifact(Guid ArtifactId, Guid CandidateId, string Kind, string FileName, long Bytes, string Sha256, DateTimeOffset CreatedAtUtc);

/// <summary>Append-only event for a package and, when applicable, one product and candidate.</summary>
public sealed record PackageHistory(long EventId, Guid PackageId, Guid ProductId, Guid? CandidateId, string Operation, LifecycleStatus Status, DateTimeOffset AtUtc, string Actor);

/// <summary>Independent operator verification of a provider decision.</summary>
/// <param name="DeliveryId">Original reserved transfer identity.</param>
/// <param name="Edition">Edition confirmed by the distributor.</param>
/// <param name="Update">Explicit update number, including zero for a base edition.</param>
/// <param name="Decision">An explicit acceptance or rejection. Absence must never grant approval.</param>
/// <param name="NoticeReference">Unique provider reference for the verified decision.</param>
/// <param name="Reason">Optional explanation from the provider.</param>
public sealed record DeliveryNotice([property: JsonRequired] Guid DeliveryId, [property: JsonRequired] int Edition,
    [property: JsonRequired] int Update, [property: JsonRequired] DeliveryDecision Decision, [property: JsonRequired] string NoticeReference, string? Reason);

/// <summary>Evidence collected after stopping the original worker and checking intake.</summary>
public sealed record TransferResolution(bool? Received, bool WorkerStopped, string EvidenceReference);
