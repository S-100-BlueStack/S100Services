namespace ProductCatalogue.Contracts;

/// <summary>Defines the source window and exact feature comparisons the Scheduler must read.</summary>
public sealed record EncScanPlan(DateTime AfterUtc, DateTime ThroughUtc, EncSourceWindow[] Replay);

/// <summary>Requests a source-specific comparison against a retained replay bound.</summary>
public sealed record EncSourceWindow(string DatasetName, DateTime AfterUtc, DateTime? SnapshotUtc);

/// <summary>Reports the datasets affected by a leased detection scan.</summary>
/// <param name="Lease">Identifies the prepared scan attempt that observed the changes.</param>
/// <param name="DatasetNames">Distinct affected S-101 source names or S-102 dataset names. An empty array confirms a scan with no changes.</param>
/// <param name="EncChanges">Archive evidence for exactly the named S-101 sources. Omit for a bathymetric scan.</param>
public sealed record RecordDetectedChangesRequest(JobLease Lease, string[] DatasetNames, EncSourceChange[]? EncChanges = null);

/// <summary>Reports a completed archive window. Individual observations remain subject to API eligibility checks.</summary>
public sealed record EncScanResult(JobLease Lease, EncSourceChange[] Sources);

/// <summary>Identifies a source with net edits and the earliest inspected bound.</summary>
public sealed record EncSourceChange(string DatasetName, DateTime AfterUtc, EncFeatureChange[] SinceSnapshot, EncFeatureChange[] Changes);

/// <summary>Identifies an affected feature and its stable archive comparison paths.</summary>
public sealed record EncFeatureChange(string FeatureId, string Code, DateTime EditedAtUtc, bool Deleted, bool CurrentInProduct, string[] Paths);

/// <summary>Identifies a version-reserved snapshot operation and its required current-source membership.</summary>
/// <param name="DatasetName">S-101 source dataset selected for export.</param>
/// <param name="Edition">Reserved candidate edition.</param>
/// <param name="InitialDataset">Whether the source has never been published.</param>
/// <param name="RequiredFeatures">Feature IDs already observed by DPC; empty for a manual export.</param>
/// <param name="ManualWindow">Retained for wire compatibility; always null. Exports must not scan archive history.</param>
/// <param name="ThroughUtc">UTC reservation cutoff, not an archive scan instruction.</param>
public sealed record EncSnapshotPlan(string DatasetName, int Edition, bool InitialDataset, string[] RequiredFeatures, EncSourceWindow? ManualWindow, DateTime ThroughUtc)
{
    /// <summary>Published source edition to inspect if a previous candidate is unavailable.</summary>
    public int? PriorPublishedEdition { get; init; }

    /// <summary>Exact changed IDs that may need a membership check against the published source.</summary>
    public string[] PriorMembershipCandidates { get; init; } = [];

    /// <summary>Explicit removals or departures requiring a prior membership check.</summary>
    public string[] PriorExplicitRemovals { get; init; } = [];
}

/// <summary>Submits the current-source snapshot and membership of features previously observed by DPC.</summary>
/// <param name="Lease">Identity of the active job attempt.</param>
/// <param name="Yaml">The current-source export snapshot.</param>
/// <param name="IncludedFeatures">DPC-observed features actually selected for the snapshot.</param>
/// <param name="ManualChanges">Retained for wire compatibility; must be empty. Only detection receipts report archive changes.</param>
public sealed record EncSnapshotResult(JobLease Lease, string Yaml, string[] IncludedFeatures, EncFeatureChange[] ManualChanges)
{
    /// <summary>Matches against the published source snapshot for the IDs requested by the plan.</summary>
    public string[]? PriorPublishedMembers { get; init; }
}

/// <summary>Captures an immutable delivery after it has been reserved by the API.</summary>
public sealed record PublicationInput(Guid DeliveryId, string DatasetName, string Specification, int Edition, int Update, Guid RevisionId)
{
    /// <summary>Mode persisted at admission; a worker must never substitute its local mode.</summary>
    public SendToIcEncMode Mode { get; init; }
}

