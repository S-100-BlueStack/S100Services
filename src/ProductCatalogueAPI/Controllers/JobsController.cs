using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Hosting;
using ProductCatalogueAPI.Services.Artifacts;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Authenticated job inspection, lease execution and exceptional transfer resolution.</summary>
[ApiController, Route("jobs")]
public sealed class JobsController(JobService jobs, DetectionService detection, JobReceiptService receipts,
    JobCompletionService completion, ArtifactService artifacts, DistributionService distribution) : ControllerBase
{
    private const long Maximum = 512L * 1024 * 1024;
    private string Actor => User.FindFirstValue(ClaimTypes.PrimarySid) ?? User.Identity?.Name ?? throw new UnauthorizedAccessException();

    /// <summary>Inspect recent jobs without lease credentials or input payloads.</summary>
    [Authorize("productmanager:access"), HttpGet]
    public Task<ScheduledJobStatus[]> ListAsync(bool active, string? packageName, string? datasetName, Guid? candidateId, CancellationToken token) =>
        jobs.ListAsync(null, active, packageName, datasetName, candidateId, token);

    /// <summary>Inspect one job and its delivery identities.</summary>
    [Authorize("productmanager:access"), HttpGet("{id:guid}")]
    public async Task<ActionResult<ScheduledJobStatus>> GetAsync(Guid id, CancellationToken token) =>
        (await jobs.ListAsync(id, false, null, null, null, token)).SingleOrDefault() is { } job ? Ok(job) : NotFound();

    /// <summary>Queue one recurring detector window. Only detector capabilities are accepted.</summary>
    [Authorize("productmanager:execute"), HttpPost]
    public async Task<IActionResult> Enqueue(EnqueueRecurringJob request, CancellationToken token) {
        var jobId = await detection.EnqueueAsync(request, token);
        return Accepted($"/jobs/{jobId}", new { jobId });
    }

    /// <summary>Claim a free execution slot or return 204 when the queue is empty.</summary>
    [Authorize("productmanager:execute"), HttpPut("claim")]
    public async Task<ActionResult<ClaimedJob>> Claim(ClaimJobRequest request, CancellationToken token) {
        if (request.InstanceId == Guid.Empty || request.RequestId == Guid.Empty || !Enum.IsDefined(request.Capability)) return BadRequest();
        return await jobs.ClaimAsync(request, Actor, token) is { } job ? Ok(job) : NoContent();
    }

    /// <summary>Renew, verify or prepare the exact leased job.</summary>
    [Authorize("productmanager:execute"), HttpPut("{id:guid}/verify")]
    public Task<JobLeaseStatus> Verify(Guid id, VerifyJobRequest request, CancellationToken token) {
        if (request.Renew) HttpContext.Items[RequestLoggingPolicy.Heartbeat] = true;
        return jobs.VerifyAsync(id, request, Actor, token);
    }

    /// <summary>Download compiler input, exchange set or accepted catalogue bundle.</summary>
    [Authorize("productmanager:execute"), HttpPost("{id:guid}/input")]
    public async Task<IActionResult> Input(Guid id, JobInputRequest request, CancellationToken token) {
        var bytes = await artifacts.GetJobInputAsync(id, request, Actor, token);
        Response.Headers["X-Content-SHA256"] = Convert.ToHexString(SHA256.HashData(bytes));
        return File(bytes, "application/octet-stream");
    }

    /// <summary>Report an execution failure against the exact attempt.</summary>
    [Authorize("productmanager:execute"), HttpPut("{id:guid}/fail")]
    public Task<JobReceipt> Fail(Guid id, FailJobRequest request, CancellationToken token) => completion.FailAsync(id, request, Actor, token);

    /// <summary>Submit a JSON detector, snapshot, transfer or registration result, or multipart candidate artifacts.</summary>
    [Authorize("productmanager:execute"), HttpPut("{id:guid}/receipt"), Consumes("application/json", "multipart/form-data")]
    [RequestSizeLimit(Maximum), RequestFormLimits(MultipartBodyLengthLimit = Maximum)]
    public async Task<ActionResult<JobReceipt>> Receipt(Guid id, CancellationToken token) {
        try {
            if (!Request.HasFormContentType) {
                var result = await Request.ReadFromJsonAsync<CompleteJobRequest>(token);
                return result?.Lease == null ? BadRequest() : Ok(await receipts.CompleteAsync(id, result, Actor, token));
            }
            var form = await Request.ReadFormAsync(token);
            if (!Guid.TryParse(form["instanceId"], out var instance) || !Guid.TryParse(form["operationId"], out var operation) ||
                !Guid.TryParse(form["leaseId"], out var lease)) return BadRequest();
            bool? passed = null;
            if (form.TryGetValue("validationPassed", out var field)) {
                if (!bool.TryParse(field, out var value)) return BadRequest();
                passed = value;
            }
            var files = await JobUpload.ReadFiles(form.Files, token);
            return Ok(await receipts.AcceptFilesAsync(id, new(instance, operation, lease), Actor, passed, files, token));
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or System.Xml.XmlException or ArgumentException or EndOfStreamException) {
            Response.Headers[EncReceiptRejection.HeaderName] = EncReceiptRejection.InvalidArtifactMetadata;
            return BadRequest("Invalid job result or artifact evidence.");
        }
    }

    /// <summary>Request cancellation without interrupting an authoritative registration.</summary>
    [Authorize("productmanager:manage"), HttpPut("{id:guid}/cancel")]
    public async Task<IActionResult> CancelAsync(Guid id, CancellationToken token) {
        await completion.CancelAsync(id, Actor, token);
        return Accepted();
    }

    /// <summary>Resolve an uncertain handoff after independently verifying intake and stopping the worker.</summary>
    [Authorize("productmanager:distribute"), HttpPut("{id:guid}/transfers/{deliveryId:guid}/reconcile")]
    public async Task<IActionResult> ReconcileTransferAsync(Guid id, Guid deliveryId, TransferResolution resolution, CancellationToken token) {
        await distribution.ReconcileAsync(id, deliveryId, resolution, Actor, token);
        return NoContent();
    }
}