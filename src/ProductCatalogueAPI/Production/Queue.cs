using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Scheduling;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.Production.WorkflowConflict;

namespace ProductCatalogueAPI.Production;

/// <summary>Immutable job inputs. The vector binds package jobs to the exact ordered current attempts.</summary>
internal sealed record Plan(Guid?[]? Candidates = null, EncMemberPlan? Member = null, BathymetricExportPlan? Producer = null,
    EncScanPlan? Scan = null, BathymetricScanPlan? BathyScan = null, EncSnapshotPlan? Snapshot = null, PublicationInput[]? Publication = null,
    bool Repair = false, bool Manual = false, SendToIcEncMode Mode = SendToIcEncMode.Disabled);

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
    internal Plan Plan => field ??= JsonSerializer.Deserialize<Plan>(Payload) ?? throw new WorkflowConflict();
    internal JobLease Lease => new(InstanceId, OperationId, LeaseId);

    internal void Check(JobLease lease, string actor, DateTimeOffset now, bool allowCancellation = false) =>
        Require(State == ScheduledJobState.Running && WorkerSid == actor && Lease == lease && ExpiresAtUtc > now && (allowCancellation || !CancellationRequested));
}

internal sealed partial class Session
{
    internal async Task<Job> JobById(Guid id) => await Find<Job>("""
        SELECT j.*,r.lease_id,r.instance_id,r.worker_sid,r.expires_at_utc FROM dbo.Job j
        LEFT JOIN dbo.JobReceipt r ON j.job_id=r.job_id AND j.attempt=r.attempt WHERE j.job_id=@id
        """, new { id }) ?? throw new WorkflowConflict();

    internal async Task<JobReceipt?> Replay(Guid id, JobLease lease, string actor, string digest) {
        var row = await Find<Previous>("""
            SELECT r.result_hash,r.state FROM dbo.JobReceipt r JOIN dbo.Job j ON j.job_id=r.job_id
            WHERE r.job_id=@id AND j.operation_id=@OperationId AND r.lease_id=@LeaseId AND r.worker_sid=@actor
                AND r.instance_id=@InstanceId AND r.received_at_utc IS NOT NULL
            """, new { id, lease.OperationId, lease.LeaseId, lease.InstanceId, actor });
        if (row == null) return null;
        Require(row.ResultHash == digest);
        return new(row.State);
    }
    private sealed record Previous(string ResultHash, ScheduledJobState State);

    internal async Task<ScheduledJobStatus[]> Status(Guid? id, bool active, string? package, string? dataset, Guid? candidate) {
        var jobs = await Rows<Job>("""
            SELECT TOP(250) j.job_id,j.operation_id,j.job_type,j.state,j.attempt,j.max_attempts,j.package_id,j.candidate_id,
                j.created_at_utc,j.available_at_utc,j.finished_at_utc,j.cancellation_requested,j.last_failure,r.expires_at_utc,
                k.package_name,p.dataset_name,p.product_specification
            FROM dbo.Job j LEFT JOIN dbo.Package k ON j.package_id=k.package_id
            LEFT JOIN dbo.Candidate c ON c.candidate_id=j.candidate_id LEFT JOIN dbo.Product p ON c.product_id=p.product_id
            LEFT JOIN dbo.JobReceipt r ON j.job_id=r.job_id AND j.attempt=r.attempt
            WHERE (@id IS NULL OR j.job_id=@id) AND (@active=0 OR j.finished_at_utc IS NULL)
                AND (@package IS NULL OR k.package_name=@package) AND (@dataset IS NULL OR p.dataset_name=@dataset OR k.package_name=@dataset)
                AND (@candidate IS NULL OR c.candidate_id=@candidate)
            ORDER BY j.created_at_utc DESC,j.job_id
            """, new { id, active, package, dataset, candidate });
        var now = await Now();
        var deliveries = (await Rows<JobDelivery>("""
            SELECT d.job_id,d.delivery_id,d.candidate_id,p.dataset_name,p.product_specification,
                CASE d.state WHEN 0 THEN 'Reserved' WHEN 1 THEN 'Uncertain' WHEN 2 THEN 'Absent' ELSE 'Delivered' END AS Status,
                CASE d.mode WHEN 1 THEN 'Simulation' ELSE 'Live' END AS Mode
            FROM dbo.CandidateDelivery d JOIN dbo.Candidate c ON d.candidate_id=c.candidate_id
            JOIN dbo.Product p ON c.product_id=p.product_id WHERE d.job_id IN @ids
            """, new { ids = jobs.Select(j => j.JobId).ToArray() })).ToLookup(d => d.JobId);
        return jobs.Select(j => new ScheduledJobStatus(j.JobId, j.OperationId, j.JobType, j.State, j.CreatedAtUtc, j.AvailableAtUtc,
            j.FinishedAtUtc, j.Attempt, j.MaxAttempts, j.CancellationRequested, j.LastFailure) {
            DatasetName = j.DatasetName ?? j.PackageName,
            PackageName = j.PackageName,
            ProductSpecification = j.ProductSpecification,
            PackageId = j.PackageId,
            CandidateId = j.CandidateId,
            Deliveries = deliveries[j.JobId].ToArray(),
            LeaseExpired = j.State == ScheduledJobState.Running && now >= j.ExpiresAtUtc,
            LongPending = j.State == ScheduledJobState.Pending && now - j.AvailableAtUtc > TimeSpan.FromMinutes(5)
        }).ToArray();
    }
}

/// <summary>Owns operator admission, queue transitions and the common candidate execution protocol.</summary>
public sealed partial class PackageWorkflow(PackageStore store, IS128Catalogue catalogue, IOptions<ScheduledJobOptions> options,
    IOptionsMonitor<SendToIcEncOptions> profiles, IHostEnvironment environment, IConfiguration configuration, IBathymetricValidationVerifier? verifier = null)
{
    private ScheduledJobOptions Settings => options.Value;
    private SendToIcEncMode Mode(PackageRow p) => (p.Bathymetric ? profiles.Get(SendToIcEncOptions.BathymetricSectionName) : profiles.CurrentValue).Mode;
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal Task<ScheduledJobStatus[]> Jobs(Guid? id, bool active, string? package, string? dataset, Guid? candidate, CancellationToken token) =>
        store.Run(token, s => s.Status(id, active, package, dataset, candidate), true);

    private async Task<Guid> Queue(Session sql, ScheduledJobType type, Plan plan, Guid? package = null, Guid? candidate = null, Guid? operation = null) {
        var id = Guid.NewGuid();
        var budget = type is PublishDataset or PublishBathymetricSurface ? 1 : Settings.MaxAttempts;
        await sql.Exec("""
            INSERT dbo.Job(job_id,operation_id,job_type,package_id,candidate_id,payload,max_attempts)
            VALUES(@id,@operation,@type,@package,@candidate,@payload,@budget)
            """, new { id, operation = operation ?? Guid.NewGuid(), type, package, candidate, payload = JsonSerializer.Serialize(plan), budget });
        return id;
    }

    /// <summary>A repeated claim request can recover its own unexpired lease but cannot consume another attempt.</summary>
    internal Task<ClaimedJob?> Claim(ClaimJobRequest request, string actor, CancellationToken token) =>
        store.Run<ClaimedJob?>(token, async sql => {
            if (!catalogue.IsAvailable) throw new CatalogueUnavailableException();
            var existing = await sql.Find<Guid?>("SELECT job_id FROM dbo.JobReceipt WHERE request_id=@RequestId", request);
            if (existing == null) {
                var id = await sql.Find<Guid?>("""
                    SELECT TOP(1) job_id FROM dbo.Job WHERE job_type=@Capability AND state=0 AND available_at_utc<=SYSUTCDATETIME()
                    ORDER BY available_at_utc,created_at_utc,job_id
                    """, request);
                if (id == null) return null;
                await sql.Exec("""
                    UPDATE dbo.Job SET state=1,attempt=attempt+1 WHERE job_id=@id AND state=0;
                    INSERT dbo.JobReceipt(lease_id,job_id,attempt,instance_id,request_id,worker_sid,expires_at_utc)
                    SELECT NEWID(),@id,attempt,@InstanceId,@RequestId,@actor,DATEADD(second,@seconds,SYSUTCDATETIME()) FROM dbo.Job WHERE job_id=@id;
                    UPDATE dbo.Candidate SET status=@validating WHERE candidate_id=(SELECT candidate_id FROM dbo.Job WHERE job_id=@id AND job_type=3);
                    """, new { id, request.InstanceId, request.RequestId, actor, seconds = Settings.LeaseSeconds, validating = LifecycleStatus.Validating });
                existing = id;
            }
            var job = await sql.JobById(existing.Value);
            var now = await sql.Now();
            Require(job.JobType == request.Capability && job.InstanceId == request.InstanceId && job.WorkerSid == actor &&
                job.State == ScheduledJobState.Running && job.ExpiresAtUtc > now &&
                await sql.One<Guid>("SELECT request_id FROM dbo.JobReceipt WHERE lease_id=@LeaseId", new { job.LeaseId }) == request.RequestId);
            return new(job.JobId, job.JobType, job.Lease, job.ExpiresAtUtc - now, job.Attempt) { EncMember = job.Plan.Member };
        });

    /// <summary>Bind the job to its current candidates, authoritative mapping and published base.</summary>
    private async Task<PackageRow> Fence(Session sql, Job job, IReadOnlyList<CatalogueMember> members) {
        var p = await sql.Load(job.PackageId!.Value);
        Require(!p.Held && (Membership.Matches(p, members) || job.JobType == CatalogueDataset && Membership.Matches(p, members, true)));
        if (job.Plan.Candidates != null) Require(p.Identities.SequenceEqual(job.Plan.Candidates));
        if (job.CandidateId is Guid id) {
            var c = p.Products.SingleOrDefault(x => x.CurrentCandidateId == id)?.Current;
            Require(c != null && (job.JobType == ValidateDataset ? c.Status == LifecycleStatus.Validating : c.Status == LifecycleStatus.Exporting));
        }
        if (job.JobType == CatalogueDataset) Require(p.Accepted && p.Primary.Transfer!.Mode == job.Plan.Mode.ToString());
        if (job.IsPublication) Require(Mode(p) == job.Plan.Mode && (job.Plan.Mode == SendToIcEncMode.Live ||
            job.Plan.Mode == SendToIcEncMode.Simulation && environment.IsDevelopment()));
        return p;
    }

    internal Task<Job> Inspect(Guid id, JobLease lease, string actor, CancellationToken token) => store.Run(token, async sql => {
        var job = await sql.JobById(id);
        job.Check(lease, actor, await sql.Now());
        return job;
    }, true);

    /// <summary>Renewal is SQL-only. Irreversible handoff requires a unique preparation and fresh catalogue verification.</summary>
    internal async Task<JobLeaseStatus> Verify(Guid id, VerifyJobRequest request, string actor, CancellationToken token) {
        IReadOnlyList<CatalogueMember>? fresh = null;
        if (!request.Renew && (await Inspect(id, request.Lease, actor, token)).IsPublication)
            fresh = await catalogue.ObserveAsync(token);
        return await store.Run(token, async sql => {
            var j = await sql.JobById(id);
            j.Check(request.Lease, actor, await sql.Now());
            if (request.Renew) {
                Require(!request.Prepare);
                await sql.Exec("UPDATE dbo.JobReceipt SET expires_at_utc=DATEADD(second,@seconds,SYSUTCDATETIME()) WHERE lease_id=@LeaseId",
                    new { seconds = Settings.LeaseSeconds, j.LeaseId });
                return new JobLeaseStatus(TimeSpan.FromSeconds(Settings.LeaseSeconds));
            }
            if (j.PackageId != null) await Fence(sql, j, fresh ?? catalogue.Members);
            if (j.IsPublication && request.Prepare) {
                Require(!j.Prepared);
                await sql.Exec("UPDATE dbo.Job SET prepared=1 WHERE job_id=@id", new { id });
            }
            else if (j.IsPublication) Require(j.Prepared);
            var left = j.ExpiresAtUtc - await sql.Now();
            Require(left > TimeSpan.Zero);
            return new JobLeaseStatus(left) {
                Scan = j.Plan.Scan,
                BathymetricScan = j.Plan.BathyScan,
                BathymetricExport = j.Plan.Producer,
                Snapshot = j.Plan.Snapshot,
                Publication = request.Prepare ? j.Plan.Publication : null
            };
        });
    }
}