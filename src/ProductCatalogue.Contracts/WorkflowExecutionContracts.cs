namespace ProductCatalogue.Contracts;

/// <summary>Defines the source window and exact feature comparisons the Scheduler must read.</summary>
public sealed record EncScanPlan(DateTime AfterUtc, DateTime ThroughUtc, EncSourceWindow[] Replay);

/// <summary>Requests a source-specific comparison against a retained replay bound.</summary>
public sealed record EncSourceWindow(string DatasetName, DateTime AfterUtc, DateTime? SnapshotUtc);

/// <summary>Reports a completed archive window. Individual observations remain subject to API eligibility checks.</summary>
public sealed record EncScanResult(JobLease Lease, EncSourceChange[] Sources);

/// <summary>Identifies a source with net edits and the earliest inspected bound.</summary>
public sealed record EncSourceChange(string DatasetName, DateTime AfterUtc, EncFeatureChange[] SinceSnapshot, EncFeatureChange[] Changes);

/// <summary>Identifies an affected feature and its stable archive comparison paths.</summary>
public sealed record EncFeatureChange(string FeatureId, string Code, DateTime EditedAtUtc, bool Deleted, bool CurrentInProduct, string[] Paths);

/// <summary>Identifies a version-reserved snapshot operation and its required source membership.</summary>
public sealed record EncSnapshotPlan(string DatasetName, int Edition, bool InitialDataset, string[] RequiredFeatures, EncSourceWindow? ManualWindow, DateTime ThroughUtc)
{
    /// <summary>Published source edition to inspect if a previous candidate is unavailable.</summary>
    public int? PriorPublishedEdition { get; init; }

    /// <summary>Exact changed IDs that may need a membership check against the published source.</summary>
    public string[] PriorMembershipCandidates { get; init; } = [];

    /// <summary>Explicit removals or departures requiring a prior membership check.</summary>
    public string[] PriorExplicitRemovals { get; init; } = [];
}

/// <summary>Submits the verified source snapshot and its observed changed-feature membership.</summary>
public sealed record EncSnapshotResult(JobLease Lease, string Yaml, string[] IncludedFeatures, EncFeatureChange[] ManualChanges)
{
    /// <summary>Matches against the published source snapshot for the IDs requested by the plan.</summary>
    public string[]? PriorPublishedMembers { get; init; }
}

/// <summary>Captures an immutable live delivery after it has been reserved by the API.</summary>
public sealed record PublicationInput(Guid DeliveryId, string DatasetName, string Specification, int Edition, int Update);

/// <summary>Reports the exact transfer outcome. A failed transfer can require operator reconciliation.</summary>
public sealed record PublicationResult(JobLease Lease, Guid DeliveryId, bool Delivered);

/// <summary>Specifies simulation or the one-time transfer payload.</summary>
public sealed record PublicationDispatch(bool Simulation, PublicationInput? Transfer) {
    /// <summary>Exact transfer handoffs reserved together for a paired ENC send.</summary>
    public PublicationInput[]? PairTransfers { get; init; }
}

/// <summary>Requests bytes for the exact prepared delivery under its original lease.</summary>
public sealed record PublicationDownload(JobLease Lease, Guid DeliveryId);

/// <summary>Reports every dataset identified by a complete bathymetric scan of the issued window.</summary>
public sealed record BathymetricScanResult(JobLease Lease, BathymetricScanPlan Window, string[] DatasetNames);
