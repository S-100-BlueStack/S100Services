using System.Text.Json;
using ProductCatalogue.Contracts;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Models;

/// <summary>Immutable job inputs. The vector binds package jobs to the exact ordered current attempts.</summary>
internal sealed record JobPlan(Guid?[]? Candidates = null, EncMemberPlan? Member = null, BathymetricExportPlan? Producer = null,
    EncScanPlan? Scan = null, BathymetricScanPlan? BathyScan = null, EncSnapshotPlan? Snapshot = null, PublicationInput[]? Publication = null,
    bool Force = false, bool Manual = false, bool ReplayUnpublished = false, SendToIcEncMode Mode = SendToIcEncMode.Disabled);

/// <summary>SQL queue row with the most recent attempt. Never exposed to HTTP callers.</summary>
internal sealed class Job
{
    public Guid JobId { get; set; }
    public Guid OperationId { get; set; }
    public Guid? PackageId { get; set; }
    public Guid? CandidateId { get; set; }
    public ScheduledJobType JobType { get; set; }
    public ScheduledJobState State { get; set; }
    public int Attempt { get; set; }
    public int MaxAttempts { get; set; }
    public bool Prepared { get; set; }
    public bool CancellationRequested { get; set; }
    public string Payload { get; set; } = "";
    public string? WorkerSid { get; set; }
    public Guid InstanceId { get; set; }
    public Guid LeaseId { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset AvailableAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
    public JobFailureCode? LastFailure { get; set; }
    public string? DatasetName { get; set; }
    public string? ProductSpecification { get; set; }
    public string? PackageName { get; set; }
    internal bool IsPublication => JobType is PublishDataset or PublishBathymetricSurface;
    internal JobPlan Plan => field ??= JsonSerializer.Deserialize<JobPlan>(Payload) ?? throw new WorkflowConflict();
    internal JobLease Lease => new(InstanceId, OperationId, LeaseId);

    internal void Check(JobLease lease, string actor, DateTimeOffset now, bool allowCancellation = false) =>
        Require(State == ScheduledJobState.Running && WorkerSid == actor && Lease == lease && ExpiresAtUtc > now && (allowCancellation || !CancellationRequested));
}
