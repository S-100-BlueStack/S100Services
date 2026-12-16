using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Models;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Persists job reservations, claim attempts, lease ownership and receipt replay evidence.</summary>
internal sealed class JobRepository(SqlSession db)
{
    internal async Task<Job> JobById(Guid id) => await db.Find<Job>("""
        SELECT j.*,r.lease_id,r.instance_id,r.worker_sid,r.expires_at_utc FROM dbo.Job j
        LEFT JOIN dbo.JobReceipt r ON j.job_id=r.job_id AND j.attempt=r.attempt WHERE j.job_id=@id
        """, new { id }) ?? throw new WorkflowConflict();

    internal async Task<JobReceipt?> Replay(Guid id, JobLease lease, string actor, string digest) {
        var row = await db.Find<Previous>("""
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
        var jobs = await db.Rows<Job>("""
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
        var now = await db.Now();
        var deliveries = (await db.Rows<JobDelivery>("""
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
    internal Task<Guid?> FindOperation(EnqueueRecurringJob request) =>
        db.Find<Guid?>("SELECT job_id FROM dbo.Job WHERE operation_id=@RequestId AND job_type=@JobType", request);

    internal Task<Guid?> FindActive(ScheduledJobType type) =>
        db.Find<Guid?>("SELECT job_id FROM dbo.Job WHERE job_type=@type AND finished_at_utc IS NULL", new { type });

    internal Task Insert(Guid id, Guid operation, ScheduledJobType type, JobPlan plan, Guid? package, Guid? candidate, int budget) =>
        db.Exec("""
            INSERT dbo.Job(job_id,operation_id,job_type,package_id,candidate_id,payload,max_attempts)
            VALUES(@id,@operation,@type,@package,@candidate,@payload,@budget)
            """, new { id, operation, type, package, candidate, payload = JsonSerializer.Serialize(plan), budget });

    /// <summary>A repeated claim returns the original job. The caller verifies the exact attempt and owner.</summary>
    internal async Task<Guid?> Claim(ClaimJobRequest request, string actor, int seconds) {
        var existing = await db.Find<Guid?>("SELECT job_id FROM dbo.JobReceipt WHERE request_id=@RequestId", request);
        if (existing.HasValue) return existing;
        var id = await db.Find<Guid?>("""
            SELECT TOP(1) job_id FROM dbo.Job WHERE job_type=@Capability AND state=0 AND available_at_utc<=SYSUTCDATETIME()
            ORDER BY available_at_utc,created_at_utc,job_id
            """, request);
        if (id == null) return null;
        await db.Exec("""
            UPDATE dbo.Job SET state=1,attempt=attempt+1 WHERE job_id=@id AND state=0;
            INSERT dbo.JobReceipt(lease_id,job_id,attempt,instance_id,request_id,worker_sid,expires_at_utc)
            SELECT NEWID(),@id,attempt,@InstanceId,@RequestId,@actor,DATEADD(second,@seconds,SYSUTCDATETIME()) FROM dbo.Job WHERE job_id=@id;
            UPDATE dbo.Candidate SET status=@validating WHERE candidate_id=(SELECT candidate_id FROM dbo.Job WHERE job_id=@id AND job_type=3);
            """, new { id, request.InstanceId, request.RequestId, actor, seconds, validating = LifecycleStatus.Validating });
        return id;
    }

    internal Task<Guid> ClaimRequest(Guid leaseId) =>
        db.One<Guid>("SELECT request_id FROM dbo.JobReceipt WHERE lease_id=@leaseId", new { leaseId });

    internal Task Renew(Guid leaseId, int seconds) =>
        db.Exec("UPDATE dbo.JobReceipt SET expires_at_utc=DATEADD(second,@seconds,SYSUTCDATETIME()) WHERE lease_id=@leaseId", new { seconds, leaseId });

    internal Task Prepare(Guid id) => db.Exec("UPDATE dbo.Job SET prepared=1 WHERE job_id=@id", new { id });

    internal Task Cancel(Guid id) => db.Exec("UPDATE dbo.Job SET cancellation_requested=1 WHERE job_id=@id", new { id });

    internal Task<Guid[]> Expired() => db.Rows<Guid>("""
        SELECT TOP(32) job_id FROM dbo.JobReceipt WHERE received_at_utc IS NULL AND expires_at_utc<=SYSUTCDATETIME()
        ORDER BY expires_at_utc
        """);

    /// <summary>Distinguish expiry from worker completion using SQL time at the end of the transaction.</summary>
    internal Task<int> CloseAttempt(Guid leaseId, ScheduledJobState state, string digest, JobFailureCode? failure) =>
        db.Exec("""
            UPDATE dbo.JobReceipt SET state=@state,result_hash=@digest,received_at_utc=SYSUTCDATETIME(),failure=@failure
            WHERE lease_id=@leaseId AND received_at_utc IS NULL AND
            ((@expired=1 AND expires_at_utc<=SYSUTCDATETIME()) OR (@expired=0 AND expires_at_utc>SYSUTCDATETIME()))
            """, new { state, digest, failure, leaseId, expired = failure == JobFailureCode.LeaseExpired });

    internal Task SetResult(Guid jobId, ScheduledJobState state, JobFailureCode? failure, int delay) =>
        db.Exec("""
            UPDATE dbo.Job SET state=@state,last_failure=@failure,finished_at_utc=CASE WHEN @state=0 THEN NULL ELSE SYSUTCDATETIME() END,
                available_at_utc=CASE WHEN @state=0 THEN DATEADD(second,@delay,SYSUTCDATETIME()) ELSE available_at_utc END
            WHERE job_id=@jobId
            """, new { jobId, state, failure, delay });
}
