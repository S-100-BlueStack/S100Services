using System.Text.Json.Serialization;

namespace ProductCatalogue.Contracts;

/// <summary>Identifies queued work and externally initiated scan attempts on the execution protocol.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScheduledJobType>))]
public enum ScheduledJobType
{
    /// <summary>Reads the bathymetric sources over a fixed UTC window.</summary>
    DetectBathymetricSurfaceChanges = 1,
    /// <summary>Compiles one exact member of a verified ENC snapshot.</summary>
    ExportDataset = 2,
    /// <summary>Runs provider validation against the exact compiled exchange set.</summary>
    ValidateDataset = 3,
    /// <summary>Retrieves a bounded page of validation mailbox evidence on the execution host.</summary>
    PollDeliveryDecisionEmails = 4,
    /// <summary>Runs the external S-128 writer for durably accepted packages and reports completion.</summary>
    CatalogueDataset = 6,
    /// <summary>Compares archived ENC source data against the last committed checkpoint.</summary>
    DetectENCChanges = 7,
    /// <summary>Delivers the exact candidate exchange sets to the configured distributor.</summary>
    PublishDataset = 10,
    /// <summary>Produces and validates a reserved S-102 exchange set on an external execution host.</summary>
    ExportBathymetricSurface = 11,
    /// <summary>Transfers a validated bathymetric candidate through the independently configured intake.</summary>
    PublishBathymetricSurface = 12,
}

/// <summary>Reports queue progress independently of any product workflow state.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScheduledJobState>))]
public enum ScheduledJobState
{
    /// <summary>Waiting until an execution slot and retry time are available.</summary>
    Pending = 0,
    /// <summary>Assigned to an execution identity under a time-limited lease.</summary>
    Running = 1,
    /// <summary>The API accepted the result and committed its applicable domain changes.</summary>
    Succeeded = 2,
    /// <summary>The attempt budget was exhausted or the job received a permanent failure.</summary>
    Failed = 3,
    /// <summary>An operator stopped further claims and the lease was released or expired.</summary>
    Cancelled = 4,
    /// <summary>The job no longer matches the domain state that it was created against.</summary>
    Superseded = 5
}

/// <summary>Classifies execution failures without transporting exception text or credentials.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobFailureCode>))]
public enum JobFailureCode
{
    /// <summary>An execution prerequisite could not be used.</summary>
    ExecutionFailed = 1,
    /// <summary>The execution operation has no implementation on this worker.</summary>
    ExecutionNotImplemented = 2,
    /// <summary>The worker lost its lease before the API accepted a result.</summary>
    LeaseExpired = 3,
    /// <summary>The API explicitly rejected the submitted ENC artifact; recompiling the same reservation is not retried automatically.</summary>
    ResultRejected = 4,
    /// <summary>Source content is invalid; requires correction or an explicit operator retry.</summary>
    BathymetricInvalidSource = 5,
    /// <summary>The producer failed; bounded retry of the reserved observation is permitted.</summary>
    BathymetricProductionFailed = 6,
    /// <summary>Technical validation identified a deterministic product failure.</summary>
    BathymetricValidationFailed = 7,
    /// <summary>The validator infrastructure could not establish a result.</summary>
    BathymetricValidatorUnavailable = 8,
    /// <summary>The producer could not upload its output before completing the receipt.</summary>
    BathymetricArtifactUploadFailed = 9,
    /// <summary>The producer cancelled this execution; retain source observations for recovery.</summary>
    BathymetricCancelled = 10,
    /// <summary>Source content must be corrected before production.</summary>
    InvalidSource = 11,
    /// <summary>The compiler rejected the reserved input or produced invalid output.</summary>
    ProductionFailed = 12,
    /// <summary>The compiler host or process was unavailable.</summary>
    CompilerUnavailable = 13,
    /// <summary>The validation service could not provide a verdict.</summary>
    ValidatorUnavailable = 14,
    /// <summary>Input or receipt transport failed.</summary>
    TransferInterrupted = 15,
    /// <summary>The worker exceeded its execution deadline.</summary>
    ExecutionTimeout = 16,
    /// <summary>The authoritative base no longer matches the reservation.</summary>
    VersionConflict = 17,
    /// <summary>Distribution may already have occurred. Reconcile before resending.</summary>
    TransferUncertain = 18,
    /// <summary>The authoritative writer could not confirm application.</summary>
    RegistrationUnavailable = 19
}

/// <summary>Requests one job against a free execution slot.</summary>
/// <param name="InstanceId">Stable process identifier used alongside the authenticated Windows SID.</param>
/// <param name="RequestId">Stable claim identifier to reuse if the HTTP outcome is unknown.</param>
/// <param name="Capability">The job type that this slot can execute.</param>
public sealed record ClaimJobRequest(Guid InstanceId, Guid RequestId, ScheduledJobType Capability);

/// <summary>Identifies the exact execution attempt for verification, renewal and result submission.</summary>
/// <param name="InstanceId">Process identifier supplied at claim time.</param>
/// <param name="OperationId">API-issued operation identifier.</param>
/// <param name="LeaseId">API-issued identifier for this execution attempt.</param>
public sealed record JobLease(Guid InstanceId, Guid OperationId, Guid LeaseId);

/// <summary>Fixes the source window for an operation across all retries.</summary>
/// <param name="AfterUtc">Exclusive lower bound, or null for the source's initial baseline.</param>
/// <param name="ThroughUtc">Inclusive upper bound selected by the API.</param>
public sealed record BathymetricScanPlan(DateTimeOffset? AfterUtc, DateTimeOffset ThroughUtc);

/// <summary>Returns the authoritative plan and lease for a claimed execution.</summary>
/// <param name="JobId">Stable queue identifier.</param>
/// <param name="JobType">Discriminator that determines which typed execution plan applies.</param>
/// <param name="Lease">Execution attempt identity.</param>
/// <param name="LeaseLifetime">API-calculated remaining lease time measured at the server.</param>
/// <param name="Attempt">Execution attempt number, beginning at one.</param>
public sealed record ClaimedJob(Guid JobId, ScheduledJobType JobType, JobLease Lease, TimeSpan LeaseLifetime, int Attempt)
{
    /// <summary>Exact member, published observation and reserved candidate when this is an ENC job.</summary>
    public EncMemberPlan? EncMember { get; init; }
}

/// <summary>Defines the immutable identifiers and versions checked before any ENC executor mutation.</summary>
/// <param name="PackageId">Verified shared source snapshot identifier.</param>
/// <param name="SourceDatasetName">S-101 source whose snapshot both members use.</param>
/// <param name="DatasetName">Exact compiled cell.</param>
/// <param name="Specification">S101 or S57.</param>
/// <param name="RevisionId">Reserved candidate revision.</param>
/// <param name="PublishedEdition">Observed S-128 edition.</param>
/// <param name="PublishedUpdate">Observed S-128 update.</param>
/// <param name="Edition">Reserved export edition.</param>
/// <param name="Update">Reserved export update.</param>
/// <param name="WorkflowVersion">Base64 SQL workflow concurrency token.</param>
/// <param name="SourceThroughUtc">Archive cutoff for the verified source snapshot.</param>
/// <param name="ExchangeSetId">Exact immutable input when this is a validation job.</param>
public sealed record EncMemberPlan(Guid PackageId, string SourceDatasetName, string DatasetName, string Specification, Guid RevisionId,
    int PublishedEdition, int PublishedUpdate, int Edition, int Update, string WorkflowVersion, DateTimeOffset SourceThroughUtc, Guid? ExchangeSetId);

/// <summary>Signals that the worker could not finish an execution attempt.</summary>
/// <param name="Lease">The execution attempt that failed.</param>
/// <param name="Code">A restricted diagnostic code. The API decides whether to retry.</param>
public sealed record FailJobRequest(JobLease Lease, JobFailureCode Code);

/// <summary>Returns the outcome committed when the attempt's receipt was first accepted.</summary>
/// <param name="State">Job state immediately after processing this attempt.</param>
public sealed record JobReceipt(ScheduledJobState State);

/// <summary>Returns the remaining execution time without disclosing internal job data.</summary>
/// <param name="LeaseLifetime">Remaining lease lifetime measured at the server.</param>
public sealed record JobLeaseStatus(TimeSpan LeaseLifetime)
{
    /// <summary>Fixed archive scan window for a detection job.</summary>
    public EncScanPlan? Scan { get; init; }
    /// <summary>Fixed historical source window for a bathymetric scan.</summary>
    public BathymetricScanPlan? BathymetricScan { get; init; }
    /// <summary>Version and source cutoff for a bathymetric producer.</summary>
    public BathymetricExportPlan? BathymetricExport { get; init; }
    /// <summary>Immutable source preparation plan for an export without a compiled-member reservation.</summary>
    public EncSnapshotPlan? Snapshot { get; init; }
    /// <summary>One-time transport handoff for a publication job.</summary>
    public PublicationInput[]? Publication { get; init; }
}

/// <summary>Summarizes queue progress for operators without exposing execution credentials.</summary>
/// <param name="JobId">Stable queue identifier.</param>
/// <param name="OperationId">Stable identifier for the scheduled operation.</param>
/// <param name="JobType">Type of scheduled work.</param>
/// <param name="State">Current queue state.</param>
/// <param name="CreatedAtUtc">UTC creation time.</param>
/// <param name="AvailableAtUtc">Earliest permitted execution time.</param>
/// <param name="FinishedAtUtc">UTC terminal time, when available.</param>
/// <param name="Attempt">Number of lease assignments.</param>
/// <param name="MaxAttempts">Attempt budget for this operation.</param>
/// <param name="CancellationRequested">Whether an operator requested cancellation.</param>
/// <param name="LastFailure">Most recent accepted failure or observed lease expiration.</param>
public sealed record ScheduledJobStatus(Guid JobId, Guid OperationId, ScheduledJobType JobType, ScheduledJobState State,
    DateTimeOffset CreatedAtUtc, DateTimeOffset AvailableAtUtc, DateTimeOffset? FinishedAtUtc, int Attempt,
    int MaxAttempts, bool CancellationRequested, JobFailureCode? LastFailure)
{
    /// <summary>Actual reservations for this publication job. Receipt success alone gives no transfer guarantee.</summary>
    public JobDelivery[] Deliveries { get; init; } = [];

    /// <summary>Whether SQL UTC has passed the running lease deadline.</summary>
    public bool LeaseExpired { get; init; }

    /// <summary>Pending work with a previous attempt, including backoff.</summary>
    public bool AwaitingRetry => State == ScheduledJobState.Pending && Attempt > 0;

    /// <summary>Whether pending work has been due for at least five minutes.</summary>
    public bool LongPending { get; init; }

    /// <summary>Busy, RecentlyObserved or NotRecentlyObserved for pending work of this type.</summary>
    public string? CapabilityObservation { get; init; }

    /// <summary>Whether a failed operation has used its full attempt budget.</summary>
    public bool AttemptsExhausted => State == ScheduledJobState.Failed && Attempt >= MaxAttempts;

    /// <summary>Exact dataset targeted by member or standalone work.</summary>
    public string? DatasetName { get; init; }

    /// <summary>IHO specification of the dataset or source scanned by the job.</summary>
    public string? ProductSpecification { get; init; }

    /// <summary>Canonical S-101 package name for package work and its member jobs.</summary>
    public string? PackageName { get; init; }

    /// <summary>Exact ENC snapshot when the job has been bound to a package build.</summary>
    public Guid? PackageId { get; init; }

    /// <summary>Exact revision for a job targeting one candidate, when assigned.</summary>
    public Guid? RevisionId { get; init; }
}

/// <summary>Current evidence for one exact transfer. Delivered awaits a decision. Simulation never implies a live transfer.</summary>
public sealed record JobDelivery(Guid JobId, Guid DeliveryId, Guid RevisionId, string DatasetName, string ProductSpecification, string Status, string Mode);

/// <summary>Requests a scan tick. Only implemented recurring jobs are admitted.</summary>
public sealed record EnqueueRecurringJob(Guid RequestId, ScheduledJobType JobType);

/// <summary>Verifies a lease, optionally renewing it or requesting the initial execution plan.</summary>
public sealed record VerifyJobRequest(JobLease Lease, bool Renew = false, bool Prepare = false);

/// <summary>Reports one typed result under the exact execution lease.</summary>
public sealed record CompleteJobRequest(JobLease Lease, EncSourceChange[]? Changes = null, EncSnapshotResult? Snapshot = null,
    PublicationOutcome[]? Transfers = null, string[]? BathymetricChanges = null);

/// <summary>Identifies the S-102 exchange set an external producer must build for a leased job.</summary>
/// <param name="DatasetName">Exact S-128 dataset identity.</param>
/// <param name="PublishedEdition">Edition observed before queuing the candidate.</param>
/// <param name="Edition">Reserved positive edition to declare in the exchange catalogue.</param>
/// <param name="ThroughUtc">Inclusive historical source cutoff.</param>
public sealed record BathymetricExportPlan(string DatasetName, int PublishedEdition, int Edition, DateTimeOffset ThroughUtc)
{
    /// <summary>Exact product specification for the standalone producer.</summary>
    public string ProductSpecification => "S-102";
    /// <summary>S-102 production always reserves a new edition, not an update.</summary>
    public int Update => 0;
    /// <summary>The authoritative base update is required to be zero.</summary>
    public int PublishedUpdate => 0;
}

/// <summary>Records the transport outcome for one reserved delivery.</summary>
public sealed record PublicationOutcome(Guid DeliveryId, bool Delivered);

/// <summary>Identifies execution input, optionally for a specific reserved delivery.</summary>
public sealed record JobInputRequest(JobLease Lease, Guid? DeliveryId = null);
