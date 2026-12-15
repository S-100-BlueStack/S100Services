using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using System.Security.Cryptography;
using System.Text;
using ProductCatalogueAPI.Services.Detection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Hosting;
using ProductCatalogueAPI.Services.BathymetricSurfaces;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Exposes API-owned job inspection and a Windows-authenticated execution protocol.</summary>
/// <param name="jobs">Repository for the ProductCatalogue System database.</param>
/// <param name="catalogue">Authoritative S-128 version check for ENC executions.</param>
/// <param name="publication">Distributor execution workflow.</param>
/// <param name="source">ENC source workflow.</param>
/// <param name="accepted">Accepted revision application workflow.</param>
/// <param name="logger">Reports committed queue outcomes without logging payloads or credentials.</param>
/// <param name="deliveries">Repository owning persisted delivery reconciliation.</param>
/// <param name="acceptedBathymetry">Standalone accepted S-102 application and finalization workflow.</param>
[ApiController]
[Route("jobs")]
public sealed class JobsController(ScheduledJobRepository jobs, EncCatalogueVersionFence catalogue, ScheduledPublication publication,
    ScheduledEncWorkflow source, AcceptedEncPublicationWorkflow accepted, ILogger<JobsController> logger, IcEncDeliveryRepository deliveries, AcceptedBathymetricPublicationWorkflow? acceptedBathymetry = null) : ControllerBase
{
    /// <summary>Route name used for the Location of an accepted export.</summary>
    private const long MaximumRequestBytes = 512L * 1024 * 1024;

    internal const string StatusRoute = "ScheduledJobStatus";

    /// <summary>Lists recent jobs in the SQL-backed queue.</summary>
    /// <param name="active">Limits the result to queued or leased work.</param>
    /// <param name="packageId">Optionally filters by an exact ENC package.</param>
    /// <param name="token">Cancels the queue read.</param>
    /// <param name="datasetName">Optional dataset name.</param>
    /// <param name="productSpecification">Optional specification for dataset or detector jobs.</param>
    /// <param name="packageName">Optional canonical ENC package name.</param>
    /// <param name="revisionId">Optional exact revision targeted by a dataset job.</param>
    /// <param name="includePackageJobs">Includes package-level work anchored to the selected S-101 dataset.</param>
    /// <returns>Recent scheduled jobs.</returns>
    [Authorize("productmanager:access")]
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ScheduledJobStatus>>> ListAsync([FromQuery] bool active, [FromQuery] Guid? packageId,
        CancellationToken token, [FromQuery] string? datasetName = null, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null,
        [FromQuery] string? packageName = null, [FromQuery] Guid? revisionId = null, [FromQuery] bool includePackageJobs = false) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
            return BadRequest("Invalid productSpecification.");
        return Ok(await jobs.ListAsync(active, token, packageId, datasetName, selectedSpecification, packageName, revisionId, includePackageJobs));
    }

    /// <summary>Gets status for a stable API job ID.</summary>
    /// <param name="id">Identifier returned by the execution queue.</param>
    /// <param name="token">Cancels the queue read.</param>
    /// <returns>The job status, or HTTP 404.</returns>
    [Authorize("productmanager:access")]
    [HttpGet("{id:guid}", Name = StatusRoute)]
    public async Task<ActionResult<ScheduledJobStatus>> GetAsync(Guid id, CancellationToken token) {
        var job = await jobs.GetAsync(id, token);
        return job is null ? NotFound() : Ok(job);
    }

    /// <summary>Reconciles an exact uncertain transfer after independent provider verification and confirmation that the original worker stopped.</summary>
    /// <param name="id">Original publication job ID.</param>
    /// <param name="deliveryId">Exact reserved delivery ID.</param>
    /// <param name="datasetName">Dataset that owns the delivery.</param>
    /// <param name="productSpecification">Exact delivered specification.</param>
    /// <param name="request">Verified outcome and evidence reference.</param>
    /// <param name="token">Cancels reconciliation.</param>
    /// <returns>HTTP 204 for a confirmed outcome, or HTTP 409 for conflicting or ineligible evidence.</returns>
    [Authorize("productmanager:distribute")]
    [HttpPut("{id:guid}/transfers/{deliveryId:guid}/reconcile")]
    public async Task<IActionResult> ReconcileTransferAsync(Guid id, Guid deliveryId, [FromQuery, Required] string datasetName,
        [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification,
        TransferResolutionRequest request, CancellationToken token) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
            specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102) ||
            !BathymetricSurfaceService.IsDatasetName(datasetName) || !request.WorkerStopped || request.Received is null ||
            id == Guid.Empty || deliveryId == Guid.Empty || request.EvidenceReference is not { Length: > 0 and <= 128 } ||
            request.EvidenceReference.StartsWith("SIMULATION-", StringComparison.OrdinalIgnoreCase) && request.Received == true ||
            request.EvidenceReference.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.' or '#' or '/')))
            return BadRequest("Provide the stopped worker, original job and delivery IDs, and a verified intake outcome.");

        return await jobs.IsTerminalPublicationAsync(id, token) &&
            await deliveries.ReconcileOrphanedEncAsync(deliveryId, id, request.Received.Value, request.EvidenceReference,
                User.FindFirst(ClaimTypes.PrimarySid)?.Value ?? User.Identity?.Name, token, datasetName, specification.Value) ? NoContent() : Conflict();
    }

    /// <summary>Claims at most one job of the supported type for a free execution slot.</summary>
    /// <param name="request">Worker instance, claim request ID and supported capability.</param>
    /// <param name="token">Cancels the claim request.</param>
    /// <returns>The claimed execution, or HTTP 204 when no eligible work exists.</returns>
    [Authorize("productmanager:execute")]
    [HttpPut("claim")]
    public async Task<ActionResult<ClaimedJob>> ClaimAsync(ClaimJobRequest request, CancellationToken token) {
        if (request.InstanceId == Guid.Empty || request.RequestId == Guid.Empty ||
            !Enum.IsDefined(request.Capability) || request.Capability == ScheduledJobType.PollDeliveryDecisionEmails)
            return BadRequest();

        // Avoid spending attempts while the catalogue cannot establish eligibility. This check is memory-only.
        if (!catalogue.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails {
                Status = StatusCodes.Status503ServiceUnavailable, Title = "The S-128 catalogue snapshot is temporarily unavailable."
            });
        var job = await jobs.ClaimAsync(request, WorkerSid, token);
        if (job is not null)
            logger.LogInformation("API job lease assigned. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}. InstanceId: {InstanceId}.", job.JobId, job.JobType, job.Attempt, request.InstanceId);
        // Claim only reserves the SQL attempt. Verify, input and receipt each check the current cached observation.
        return job is null ? NoContent() : Ok(job);
    }

    /// <summary>Records a failed attempt and lets the API decide whether to retry.</summary>
    /// <param name="id">Job that was executed.</param>
    /// <param name="request">Attempt identity and a restricted failure code.</param>
    /// <param name="token">Cancels the request before commit.</param>
    /// <returns>The accepted receipt, or HTTP 409 if the attempt is stale.</returns>
    [Authorize("productmanager:execute")]
    [HttpPut("{id:guid}/fail")]
    public async Task<ActionResult<JobReceipt>> FailAsync(Guid id, FailJobRequest request, CancellationToken token) {
        if (!IsValid(request.Lease) || !Enum.IsDefined(request.Code) || request.Code == JobFailureCode.LeaseExpired)
            return BadRequest();

        var receipt = await jobs.FailAsync(id, request.Lease, WorkerSid, request.Code, token);
        if (receipt is not null)
            logger.LogWarning("API accepted job failure receipt. JobId: {JobId}. Failure: {Failure}. State: {State}.", id, request.Code, receipt.State);
        else
            logger.LogWarning("API rejected job failure receipt. JobId: {JobId}.", id);
        return receipt is null ? Conflict() : Ok(receipt);
    }

    /// <summary>Requests cancellation of a queued or leased job.</summary>
    /// <param name="id">Job to stop.</param>
    /// <param name="token">Cancels the request.</param>
    /// <returns>HTTP 202 when requested, or HTTP 409 if there is no active job.</returns>
    [Authorize("productmanager:manage")]
    [HttpPut("{id:guid}/cancel")]
    public async Task<IActionResult> CancelAsync(Guid id, CancellationToken token) =>
        await jobs.GetAsync(id, token) is { JobType: not ScheduledJobType.CatalogueDataset } &&
        await jobs.CancelAsync(id, token) ? Accepted() : Conflict();

    private string WorkerSid => User.FindFirstValue(ClaimTypes.PrimarySid)!;

    /// <summary>Verifies current eligibility and can return the exact work assigned to the lease.</summary>
    [Authorize("productmanager:execute")]
    [HttpPut("{id:guid}/verify")]
    public async Task<ActionResult<JobLeaseStatus>> VerifyAsync(Guid id, VerifyJobRequest request, CancellationToken token, [FromServices] ScheduledBathymetricWorkflow bathymetry) {
        var (lease, renew, prepare) = request;
        if (renew && prepare)
            return BadRequest();
        if (!IsValid(lease))
            return BadRequest();

        var started = Stopwatch.GetTimestamp();
        var stage = "CheckSqlLease";
        ActionResult<JobLeaseStatus> Verified(JobLeaseStatus plan) {
            // Be conservative about the remaining lease when preparing work or taking a live publication observation.
            var remaining = plan.LeaseLifetime - Stopwatch.GetElapsedTime(started);
            return remaining > TimeSpan.Zero ? Ok(plan with { LeaseLifetime = remaining }) : Conflict();
        }
        try {
            if (prepare)
                logger.LogInformation("API preparing job execution plan. JobId: {JobId}.", id);
            var checkedLease = await jobs.CheckLeaseDetailsAsync(id, lease, WorkerSid, renew, token);
            if (checkedLease is null)
                return Conflict();
            var status = checkedLease.Status;
            if (renew) {
                HttpContext.Items[RequestLoggingPolicy.Heartbeat] = true;
                return Verified(status);
            }

            logger.LogInformation("API job SQL lease verified. JobId: {JobId}. JobType: {JobType}. ElapsedMs: {ElapsedMs:F1}.", id, checkedLease.JobType, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (checkedLease.EncMember is { } plan) {
                stage = "CheckS128Catalogue";
                if (!await catalogue.IsCurrentAsync(id, plan, token)) {
                    stage = "Supersede";
                    await jobs.SupersedeEncAsync(id, lease, WorkerSid, token);
                    return Conflict();
                }
            }
            if (checkedLease.JobType is ScheduledJobType.PublishDataset or ScheduledJobType.PublishBathymetricSurface) {
                stage = "CheckPublication";
                if (!await publication.IsTransferCurrentAsync(id, lease, WorkerSid, token, refreshCatalogue: !prepare, type: checkedLease.JobType))
                    return Conflict();
            }
            if (checkedLease.JobType == ScheduledJobType.CatalogueDataset) {
                stage = "CheckAcceptedRevisions";
                if (!(checkedLease.IsBathymetricApplication
                    ? acceptedBathymetry is not null && await acceptedBathymetry.IsCurrentAsync(id, lease, WorkerSid, token)
                    : await accepted.IsCurrentAsync(id, lease, WorkerSid, token)))
                    return Conflict();
            }
            if (checkedLease.JobType == ScheduledJobType.ExportBathymetricSurface) {
                var export = await bathymetry.GetExportPlanAsync(id, lease, WorkerSid, token);
                return export is null ? Conflict() : Verified(status with { BathymetricExport = export });
            }
            if (!prepare)
                return Verified(status);

            stage = "PrepareExecutionPlan";
            if (checkedLease.JobType == ScheduledJobType.DetectBathymetricSurfaceChanges)
                return await bathymetry.PlanScanAsync(id, lease, WorkerSid, token) is { } bathymetricScan
                    ? Verified(status with { BathymetricScan = bathymetricScan }) : Conflict();
            if (checkedLease.JobType == ScheduledJobType.DetectENCChanges)
                return await source.PlanScanAsync(id, lease, WorkerSid, token) is { } scan ? Verified(status with { Scan = scan }) : Conflict();
            if (checkedLease.JobType == ScheduledJobType.ExportDataset && checkedLease.EncMember is null)
                return await source.ReadSnapshotAsync(id, lease, WorkerSid, token) is { } snapshot ? Verified(status with { Snapshot = snapshot }) : Conflict();
            if (checkedLease.JobType is ScheduledJobType.PublishDataset or ScheduledJobType.PublishBathymetricSurface)
                return await publication.PrepareAsync(id, lease, WorkerSid, token, checkedLease.JobType) is { } transfers ? Verified(status with { Publication = transfers }) : Conflict();
            return Verified(status);
        }
        finally {
            if (!renew)
                logger.LogInformation("API job verification ended. JobId: {JobId}. Stage: {Stage}. ElapsedMs: {ElapsedMs:F1}. RequestCancelled: {RequestCancelled}.", id, stage, Stopwatch.GetElapsedTime(started).TotalMilliseconds, token.IsCancellationRequested);
        }

    }

    private static bool IsValid(JobLease? lease) =>
        lease is not null && lease.InstanceId != Guid.Empty && lease.OperationId != Guid.Empty && lease.LeaseId != Guid.Empty;

    /// <summary>Enqueues an implemented recurring tick, coalescing concurrent requests.</summary>
    [Authorize("productmanager:execute")]
    [HttpPost]
    public async Task<IActionResult> EnqueueAsync(EnqueueRecurringJob request, CancellationToken token) {
        if (request.RequestId == Guid.Empty || request.JobType is not (ScheduledJobType.DetectENCChanges or ScheduledJobType.DetectBathymetricSurfaceChanges))
            return BadRequest("Only recurring source scans can be enqueued here.");
        var id = await jobs.EnqueueDetectionAsync(request.JobType, request.RequestId, token);
        return AcceptedAtRoute(StatusRoute, new { id }, new { jobId = id });
    }

    /// <summary>Streams an immutable input authorized by the active execution lease.</summary>
    [Authorize("productmanager:execute")]
    [HttpPost("{id:guid}/input")]
    public async Task<IActionResult> InputAsync(Guid id, JobInputRequest request, CancellationToken token) {
        if (!IsValid(request.Lease) || await jobs.CheckLeaseDetailsAsync(id, request.Lease, WorkerSid, false, token) is not { } checkedLease)
            return Conflict();
        if (request.DeliveryId is Guid deliveryId)
            return await publication.IsTransferCurrentAsync(id, request.Lease, WorkerSid, token, type: checkedLease.JobType) &&
                await jobs.StreamPublicationAsync(id, request.Lease, WorkerSid, deliveryId, async (stream, hash, length, ct) => {
                    Response.ContentType = "application/octet-stream";
                    Response.ContentLength = length;
                    Response.Headers["X-Content-SHA256"] = hash;
                    await stream.CopyToAsync(Response.Body, ct);
                }, token) ? new EmptyResult() : Conflict();

        if (checkedLease.JobType == ScheduledJobType.CatalogueDataset) {
            var apply = checkedLease.IsBathymetricApplication
                ? acceptedBathymetry is null ? null : await acceptedBathymetry.PrepareAsync(id, request.Lease, WorkerSid, token)
                : await accepted.PrepareAsync(id, request.Lease, WorkerSid, token);
            return apply is null ? Conflict() : File(apply, "application/zip");
        }

        if (checkedLease.EncMember is not { } member ||
            !await catalogue.IsCurrentAsync(id, member, token))
            return Conflict();

        Response.ContentType = "application/octet-stream";
        return await jobs.StreamEncInputAsync(id, request.Lease, WorkerSid, Response.Body, token) ? new EmptyResult() : Conflict();
    }

    /// <summary>Applies a typed JSON result or a multipart artifact result under the exact execution lease.</summary>
    /// <param name="id">Job that issued the lease.</param>
    /// <param name="token">Cancels request parsing or persistence before commit.</param>
    /// <returns>The committed receipt, including an identical replay, or a conflict for a stale attempt.</returns>
    [Authorize("productmanager:execute")]
    [HttpPut("{id:guid}/receipt")]
    [Consumes("application/json", "multipart/form-data")]
    [RequestSizeLimit(MaximumRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumRequestBytes)]
    [ProducesResponseType<JobReceipt>(StatusCodes.Status200OK)]
    public async Task<ActionResult<JobReceipt>> ReceiptAsync(Guid id, CancellationToken token, [FromServices] ScheduledBathymetricWorkflow bathymetry) {
        if (Request.HasFormContentType) {
            IFormCollection form;
            try {
                form = await Request.ReadFormAsync(token);
            }
            catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException { StatusCode: StatusCodes.Status400BadRequest }) {
                return RejectArtifactReceipt(id, EncReceiptRejection.InvalidForm, "Invalid multipart receipt.");
            }
            if (!Guid.TryParse(form["instanceId"], out var instanceId) || !Guid.TryParse(form["operationId"], out var operationId) ||
                !Guid.TryParse(form["leaseId"], out var leaseId))
                return RejectArtifactReceipt(id, EncReceiptRejection.InvalidForm, "Invalid receipt identity fields.");
            bool? passed = null;
            if (form.TryGetValue("validationPassed", out var value)) {
                if (value.Count != 1 || !bool.TryParse(value, out var validationPassed))
                    return RejectArtifactReceipt(id, EncReceiptRejection.InvalidForm, "Invalid validationPassed field.");
                passed = validationPassed;
            }
            var uploadLease = new JobLease(instanceId, operationId, leaseId);
            if ((await jobs.GetAsync(id, token))?.JobType == ScheduledJobType.ExportBathymetricSurface) {
                if (!IsValid(uploadLease) || passed is null)
                    return BadRequest("A valid lease and validation result are required.");
                try {
                    var export = await bathymetry.CompleteExportAsync(id, uploadLease, WorkerSid, passed.Value, form.Files, token);
                    return export is null ? Conflict() : Ok(export);
                }
                catch (BathymetricValidationUnavailableException) {
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails { Status = 503, Title = "S-102 technical validation verifier unavailable." });
                }
                catch (Exception error) when (error is InvalidDataException or System.Xml.XmlException) {
                    return BadRequest("Invalid bathymetric exchange set or validation output.");
                }
            }
            return await AcceptArtifactsAsync(id, uploadLease, passed, form.Files, token);
        }

        if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = 256L * 1024 * 1024;
        CompleteJobRequest? request;
        try {
            request = await Request.ReadFromJsonAsync<CompleteJobRequest>(token);
        }
        catch (JsonException) {
            return BadRequest("Invalid job receipt.");
        }
        if (request is null || !IsValid(request.Lease))
            return BadRequest();

        var job = await jobs.GetAsync(id, token);
        logger.LogInformation("API processing job result receipt. JobId: {JobId}. JobType: {JobType}.", id, job?.JobType);
        var receipt = job?.JobType switch {
            ScheduledJobType.DetectBathymetricSurfaceChanges when request is { BathymetricChanges: { } datasets, Changes: null, Snapshot: null, Transfers: null } =>
                await bathymetry.AcceptScanAsync(id, request.Lease, WorkerSid, datasets, token),
            ScheduledJobType.DetectENCChanges when request is { BathymetricChanges: null, Changes: { } changes, Snapshot: null, Transfers: null } =>
                await source.AcceptScanAsync(id, WorkerSid, new(request.Lease, changes), token),
            ScheduledJobType.ExportDataset when request is { BathymetricChanges: null, Changes: null, Snapshot: { } snapshot, Transfers: null } =>
                await source.AcceptSnapshotAsync(id, WorkerSid, snapshot with { Lease = request.Lease }, token),
            ScheduledJobType.PublishDataset or ScheduledJobType.PublishBathymetricSurface when request is { BathymetricChanges: null, Changes: null, Snapshot: null, Transfers: { Length: > 0 and <= 2 } transfers }
                && transfers.All(transfer => transfer is not null && transfer.DeliveryId != Guid.Empty) =>
                await publication.SubmitAsync(id, WorkerSid, request.Lease, transfers, token, job!.JobType),
            ScheduledJobType.CatalogueDataset when request is { BathymetricChanges: null, Changes: null, Snapshot: null, Transfers: null } =>
                job.ProductSpecification == ProductSpecificationNames.S102
                    ? acceptedBathymetry is null ? null : await acceptedBathymetry.CompleteAsync(id, request.Lease, WorkerSid, token)
                    : await accepted.CompleteAsync(id, request.Lease, WorkerSid, token),
            _ => null
        };
        LogResultReceipt(id, receipt);
        return receipt is null ? Conflict() : Ok(receipt);
    }

    private async Task<ActionResult<JobReceipt>> AcceptArtifactsAsync(Guid id, JobLease lease, bool? validationPassed, IFormFileCollection outputs, CancellationToken token) {
        if (id == Guid.Empty || !IsValid(lease))
            return RejectArtifactReceipt(id, EncReceiptRejection.InvalidForm, "Invalid receipt identity.");

        var plan = await jobs.ReadEncPlanAsync(id, token);
        if (plan is null)
            return Conflict();

        var metadataFailure = GetArtifactMetadataFailure(outputs);
        if (metadataFailure is not null)
            return RejectArtifactReceipt(id, EncReceiptRejection.InvalidArtifactMetadata, metadataFailure, plan);

        logger.LogInformation("API processing ENC artifact receipt. JobId: {JobId}. DatasetName: {DatasetName}. ArtifactCount: {ArtifactCount}. Bytes: {Bytes}.", id, plan.DatasetName, outputs.Count, outputs.Sum(file => file.Length));
        var parts = new List<ScheduledJobRepository.EncOutput>(outputs.Count);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData([(byte)(validationPassed == true ? 1 : validationPassed == false ? 2 : 0)]);
        foreach (var file in outputs.OrderBy(file => file.Name, StringComparer.Ordinal).ThenBy(file => file.FileName, StringComparer.Ordinal)) {
            await using var stream = file.OpenReadStream();
            if (file.Name == "ExchangeSet") {
                try {
                    _ = ValidationOutgoingManifest.Read(stream, plan.Specification, plan.DatasetName, plan.Update);
                    // The API checks packaging and integrity only; the worker owns dataset-content validation.
                    if (plan.Specification == "S101") {
                        stream.Position = 0;
                        if (!EncExchangeSetIntegrity.HasRequiredCatalogue(stream))
                            return RejectArtifactReceipt(id, EncReceiptRejection.InvalidExchangeSetManifest, "Missing, empty, oversized or ambiguous S-101 exchange catalogue.", plan);
                    }
                }
                catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or ArgumentException) {
                    return RejectArtifactReceipt(id, EncReceiptRejection.InvalidExchangeSetManifest, $"Exchange set manifest rejected ({exception.GetType().Name}).", plan);
                }
                catch (IOException) {
                    return RejectArtifactReceipt(id, EncReceiptRejection.ArtifactReadError, "Unable to read exchange set manifest.", plan);
                }
                stream.Position = 0;
            }

            var hash = await SHA256.HashDataAsync(stream, token);
            digest.AppendData(Encoding.UTF8.GetBytes($"{file.Name}/{file.FileName}\n"));
            digest.AppendData(hash);
            parts.Add(new(file.Name, file.FileName, file, hash));
        }

        if (validationPassed is null && plan.Specification == "S101" &&
            parts.SingleOrDefault(part => part.Kind == "CatalogueSignature") is { } signature &&
            parts.SingleOrDefault(part => part.Kind == "ExchangeSet") is { } exchangeSet) {
            await using var stream = exchangeSet.File.OpenReadStream();
            if (!await EncExchangeSetIntegrity.HasSignatureAsync(stream, signature.Sha256, token))
                return RejectArtifactReceipt(id, EncReceiptRejection.CatalogueSignatureMismatch, "The catalogue signature does not match the compiled exchange set.", plan);
        }

        var matches = await catalogue.IsCurrentAsync(id, plan, token);
        var receipt = await jobs.SubmitEncAsync(id, lease, WorkerSid, matches,
            validationPassed, parts, digest.GetHashAndReset(), token);
        if (receipt is null && !matches)
            await jobs.SupersedeEncAsync(id, lease, WorkerSid, token);
        LogResultReceipt(id, receipt);
        return receipt is null ? Conflict() : Ok(receipt);
    }

    /// <summary>Identifies the first invalid artifact metadata rule without logging untrusted filenames or form values.</summary>
    /// <param name="outputs">Submitted form files.</param>
    /// <returns>A fixed safe explanation, or null when the original metadata checks pass.</returns>
    private static string? GetArtifactMetadataFailure(IFormFileCollection outputs) {
        if (outputs.Count > 10)
            return "More than ten ENC result files.";
        if (outputs.Sum(file => file.Length) > MaximumRequestBytes)
            return "Combined artifact size exceeds the receipt limit.";
        if (outputs.Any(file => file.Length <= 0))
            return "An ENC result file is empty.";
        if (outputs.Any(file => !IsSafeFileName(file.FileName)))
            return "An ENC result filename is invalid.";
        if (outputs.Any(file => !IsKnownKind(file.Name)))
            return "An ENC result artifact kind is unsupported.";
        if (outputs.Select(file => $"{file.Name}/{file.FileName}").Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputs.Count)
            return "Duplicate ENC result file identity.";
        if (outputs.Where(file => file.Name != "ValidationDiagnostic").GroupBy(file => file.Name, StringComparer.Ordinal).Any(group => group.Count() > 1))
            return "Duplicate non-diagnostic ENC artifact kind.";
        return null;
    }

    /// <summary>Returns a stable rejection code and records safe context without logging multipart values or raw parser messages.</summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="reason">Protocol-defined rejection code.</param>
    /// <param name="detail">Server-generated diagnostic, never raw request content.</param>
    /// <param name="plan">Reserved member when the identity could be resolved.</param>
    /// <returns>HTTP 400 with a safe rejection code and the existing public error message.</returns>
    private BadRequestObjectResult RejectArtifactReceipt(Guid id, string reason, string detail, EncMemberPlan? plan = null) {
        logger.LogWarning("API rejected ENC artifact receipt. JobId: {JobId}. Reason: {Reason}. Detail: {Detail}. DatasetName: {DatasetName}. Specification: {Specification}. ExpectedEdition: {ExpectedEdition}. ExpectedUpdate: {ExpectedUpdate}.",
            id, reason, detail, plan?.DatasetName, plan?.Specification, plan?.Edition, plan?.Update);
        Response.Headers[EncReceiptRejection.HeaderName] = reason;
        return BadRequest(reason switch {
            EncReceiptRejection.InvalidExchangeSetManifest or EncReceiptRejection.ArtifactReadError => "The compiled exchange set does not match the reserved dataset.",
            EncReceiptRejection.CatalogueSignatureMismatch => "The catalogue signature does not match the compiled exchange set.",
            EncReceiptRejection.InvalidArtifactMetadata => "Invalid or oversized ENC result files.",
            _ => "Invalid job receipt."
        });
    }

    /// <summary>Reports whether the API committed the result of the exact attempt.</summary>
    /// <param name="id">Stable job identifier.</param>
    /// <param name="receipt">Committed receipt, or null when the attempt was rejected.</param>
    private void LogResultReceipt(Guid id, JobReceipt? receipt) {
        if (receipt is not null)
            logger.LogInformation("API accepted job result receipt. JobId: {JobId}. State: {State}.", id, receipt.State);
        else
            logger.LogWarning("API rejected job result receipt. JobId: {JobId}.", id);
    }

    private static bool IsSafeFileName(string name) =>
        name.Length is > 0 and <= 200 && name is not ("." or "..") &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-');

    private static bool IsKnownKind(string kind) =>
        kind is "ExchangeSet" or "CompilerIndex" or "CatalogueSignature" or "ValidationDiagnostic";

}

/// <summary>Records an independently verified transfer outcome for a stopped worker.</summary>
/// <param name="Received">Whether provider intake was confirmed.</param>
/// <param name="WorkerStopped">Whether the original worker is confirmed stopped.</param>
/// <param name="EvidenceReference">Reference to the verified outcome.</param>
public sealed record TransferResolutionRequest(bool? Received, bool WorkerStopped, string EvidenceReference);
