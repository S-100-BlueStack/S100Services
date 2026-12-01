using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Exposes API-owned job inspection and a Windows-authenticated execution protocol.</summary>
/// <param name="jobs">Repository for the ProductCatalogue System database.</param>
/// <param name="catalogue">Authoritative S-128 version check for ENC executions.</param>
[ApiController]
[Route("jobs")]
public sealed class ScheduledJobsController(ScheduledJobRepository jobs, EncCatalogueVersionFence catalogue) : ControllerBase
{
    /// <summary>Lists recent jobs in the SQL-backed queue.</summary>
    /// <param name="active">Limits the result to queued or leased work.</param>
    /// <param name="packageId">Optionally filters by an exact ENC package.</param>
    /// <param name="token">Cancels the queue read.</param>
    /// <returns>Recent scheduled jobs.</returns>
    [Authorize("productmanager:access")]
    [HttpGet]
    public Task<IReadOnlyList<ScheduledJobStatus>> ListAsync([FromQuery] bool active, [FromQuery] Guid? packageId, CancellationToken token) =>
        jobs.ListAsync(active, token, packageId);

    /// <summary>Gets status for a stable API job ID.</summary>
    /// <param name="id">Identifier returned by the execution queue.</param>
    /// <param name="token">Cancels the queue read.</param>
    /// <returns>The job status, or HTTP 404.</returns>
    [Authorize("productmanager:access")]
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ScheduledJobStatus>> GetAsync(Guid id, CancellationToken token) {
        var job = await jobs.GetAsync(id, token);
        return job is null ? NotFound() : Ok(job);
    }

    /// <summary>Claims at most one job of the supported type for a free execution slot.</summary>
    /// <param name="request">Worker instance, claim request ID and supported capability.</param>
    /// <param name="token">Cancels the claim request.</param>
    /// <returns>The claimed execution, or HTTP 204 when no eligible work exists.</returns>
    [Authorize("productmanager:execute")]
    [HttpPost("claim")]
    public async Task<ActionResult<ClaimedJob>> ClaimAsync(ClaimJobRequest request, CancellationToken token) {
        if (request.InstanceId == Guid.Empty || request.RequestId == Guid.Empty ||
            !Enum.IsDefined(request.Capability))
            return BadRequest();

        var job = await jobs.ClaimAsync(request, WorkerSid, token);
        if (job?.EncMember is { } member && !await catalogue.IsCurrentAsync(job.JobId, member, token)) {
            await jobs.SupersedeEncAsync(job.JobId, job.Lease, WorkerSid, token);
            return NoContent();
        }
        return job is null ? NoContent() : Ok(job);
    }

    /// <summary>Verifies that the execution still owns the job.</summary>
    /// <param name="id">Job that was leased.</param>
    /// <param name="lease">Execution attempt issued by ProductCatalogue.</param>
    /// <param name="token">Cancels the request.</param>
    /// <returns>Current lease status, or HTTP 409.</returns>
    [Authorize("productmanager:execute")]
    [HttpPost("{id:guid}/verify")]
    public Task<ActionResult<JobLeaseStatus>> VerifyAsync(Guid id, JobLease lease, CancellationToken token) =>
        CheckAsync(id, lease, renew: false, token);

    /// <summary>Renews a current lease if the attempt has not been cancelled.</summary>
    /// <param name="id">Job that was leased.</param>
    /// <param name="lease">Execution attempt issued by ProductCatalogue.</param>
    /// <param name="token">Cancels the renewal request.</param>
    /// <returns>Renewed lease status, or HTTP 409.</returns>
    [Authorize("productmanager:execute")]
    [HttpPost("{id:guid}/heartbeat")]
    public Task<ActionResult<JobLeaseStatus>> HeartbeatAsync(Guid id, JobLease lease, CancellationToken token) =>
        CheckAsync(id, lease, renew: true, token);

    /// <summary>Records a completed scan that explicitly observed no changes.</summary>
    /// <param name="id">Job that was executed.</param>
    /// <param name="request">Live lease and exact scan window that was found empty.</param>
    /// <param name="token">Cancels before commit.</param>
    /// <returns>HTTP 204 on recording the evidence or HTTP 409 for stale attempts.</returns>
    [Authorize("productmanager:execute")]
    [HttpPost("{id:guid}/account-empty")]
    public async Task<IActionResult> RecordEmptyAsync(Guid id, CompleteJobRequest request, CancellationToken token) {
        if (!IsValid(request.Lease) || request.BathymetricScan is null)
            return BadRequest();

        return await jobs.RecordEmptyScanAsync(id, request.Lease, WorkerSid, request.BathymetricScan, token)
            ? NoContent() : Conflict();
    }

    /// <summary>Confirms a complete scan and atomically records its checkpoint.</summary>
    /// <param name="id">Job that was executed.</param>
    /// <param name="request">Attempt identity and the fixed scan bounds.</param>
    /// <param name="token">Cancels the request before commit.</param>
    /// <returns>The accepted receipt, or HTTP 409 if the execution or result is stale.</returns>
    [Authorize("productmanager:execute")]
    [HttpPost("{id:guid}/complete")]
    public async Task<ActionResult<JobReceipt>> CompleteAsync(Guid id, CompleteJobRequest request, CancellationToken token) {
        if (!IsValid(request.Lease) || request.BathymetricScan is null)
            return BadRequest();

        var receipt = await jobs.SubmitAsync(id, request.Lease, WorkerSid, request.BathymetricScan, null, token);
        return receipt is null ? Conflict() : Ok(receipt);
    }

    /// <summary>Records a failed attempt and lets the API decide whether to retry.</summary>
    /// <param name="id">Job that was executed.</param>
    /// <param name="request">Attempt identity and a restricted failure code.</param>
    /// <param name="token">Cancels the request before commit.</param>
    /// <returns>The accepted receipt, or HTTP 409 if the attempt is stale.</returns>
    [Authorize("productmanager:execute")]
    [HttpPost("{id:guid}/fail")]
    public async Task<ActionResult<JobReceipt>> FailAsync(Guid id, FailJobRequest request, CancellationToken token) {
        if (!IsValid(request.Lease) || request.Code is not (JobFailureCode.ExecutionFailed or JobFailureCode.ExecutionNotImplemented))
            return BadRequest();

        var receipt = await jobs.SubmitAsync(id, request.Lease, WorkerSid, null, request.Code, token);
        return receipt is null ? Conflict() : Ok(receipt);
    }

    /// <summary>Requests cancellation of a queued or leased job.</summary>
    /// <param name="id">Job to stop.</param>
    /// <param name="token">Cancels the request.</param>
    /// <returns>HTTP 202 when requested, or HTTP 409 if there is no active job.</returns>
    [Authorize("productmanager:manage")]
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> CancelAsync(Guid id, CancellationToken token) =>
        await jobs.CancelAsync(id, token) ? Accepted() : Conflict();

    private string WorkerSid => User.FindFirstValue(ClaimTypes.PrimarySid)!;

    private async Task<ActionResult<JobLeaseStatus>> CheckAsync(Guid id, JobLease lease, bool renew, CancellationToken token) {
        if (!IsValid(lease))
            return BadRequest();

        var status = await jobs.CheckLeaseAsync(id, lease, WorkerSid, renew, token);
        if (!renew && status is not null && await jobs.ReadEncPlanAsync(id, token) is { } plan &&
            !await catalogue.IsCurrentAsync(id, plan, token)) {
            await jobs.SupersedeEncAsync(id, lease, WorkerSid, token);
            return Conflict();
        }
        return status is null ? Conflict() : Ok(status);
    }

    private static bool IsValid(JobLease? lease) =>
        lease is not null && lease.InstanceId != Guid.Empty && lease.OperationId != Guid.Empty && lease.LeaseId != Guid.Empty;
}
