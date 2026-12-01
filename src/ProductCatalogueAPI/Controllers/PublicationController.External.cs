using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using ProductCatalogueAPI.Services.Scheduling;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Distribution;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace ProductCatalogueAPI.Controllers;

public sealed partial class PublicationController
{
    /// <summary>Queues IC-ENC submission of a validated export using the bathymetric delivery profile.</summary>
    /// <param name="datasetName">Bathymetric dataset name.</param>
    /// <param name="exportId">Exact export selected for submission.</param>
    /// <param name="cancellationToken">Cancels request validation before the job is queued.</param>
    /// <param name="operatorKey">Required IC-ENC operator header in live mode.</param>
    /// <returns>An accepted response with the job identifier, or a problem response if delivery cannot be queued.</returns>
    [Authorize("productmanager:distribute")]
    [HttpPost("bathymetric/{datasetName}/exports/{exportId:guid}/send")]
    [ProducesResponseType(typeof(BathymetricSendResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Send(string datasetName, Guid exportId, [FromServices] BathymetricSurfaceService catalogue, [FromServices] ProductExternalExportRepository repository,
        [FromServices] IOptionsMonitor<BathymetricSurfaceDeliveryOptions> deliveryOptions, CancellationToken cancellationToken,
        [FromHeader(Name = "X-ICENC-Operator-Key")] string? operatorKey = null) {
        var settings = deliveryOptions.CurrentValue;
        var mode = settings.Mode;
        if (!settings.AllowsRequest(mode))
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Bathymetric surface delivery is disabled or unavailable.");

        if (mode == SendToIcEncMode.Live) {
            if (!HasOperatorKey(settings.OperatorKey, operatorKey))
                return Forbid();
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Live bathymetric publication requires a verified IC-ENC decision adapter and S-128 writer.");
        }

        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || catalogue.ResolveDataset(datasetName)?.DatasetName is not string name)
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Bathymetric dataset not found.");

        var current = (await repository.GetCurrentAsync(name, BathymetricSurfaceService.Specification, cancellationToken)).SingleOrDefault();
        if (exportId == Guid.Empty || current is null || current.ExportId != exportId || current.Status != ExternalProductExportStatus.ReadyForDistribution)
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The selected export is not ready for distribution.");

        cancellationToken.ThrowIfCancellationRequested();
        var jobId = await publication.QueueExternalAsync(name, exportId, mode, cancellationToken);
        return jobId is Guid queued ? Accepted($"jobs/{queued:D}", new BathymetricSendResponse(queued.ToString("D"), exportId)) : Conflict();
    }

    /// <summary>Applies an explicit test decision to one already delivered simulated bathymetric revision.</summary>
    [Authorize("productmanager:distribute")]
    [HttpPost("bathymetric/{datasetName}/exports/{exportId:guid}/deliveries/{deliveryId:guid}/simulate-decision")]
    public async Task<IActionResult> SimulateBathymetricDecision(string datasetName, Guid exportId, Guid deliveryId,
        [FromBody] SimulateBathymetricDecisionRequest request, [FromServices] ProductExternalExportRepository repository,
        [FromServices] IOptionsMonitor<BathymetricSurfaceDeliveryOptions> deliveryOptions, CancellationToken token) {
        if (deliveryOptions.CurrentValue.Mode != SendToIcEncMode.Simulation)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || exportId == Guid.Empty || deliveryId == Guid.Empty || request.Accepted is not bool accepted)
            return BadRequest();
        return await repository.RecordSimulatedDecisionAsync(datasetName, BathymetricSurfaceService.Specification, exportId,
            deliveryId, accepted, User.Identity?.Name, token) ? NoContent() : Conflict();
    }

    /// <summary>Reconciles an uncertain transfer after the operator verifies the outcome with IC-ENC.</summary>
    /// <param name="datasetName">Bathymetric dataset name from the delivery record.</param>
    /// <param name="exportId">Current export associated with the uncertain delivery.</param>
    /// <param name="deliveryId">Exact handoff to reconcile.</param>
    /// <param name="request">Confirmed receipt or confirmed absence of this handoff at the intake.</param>
    /// <param name="cancellationToken">Cancels the reconciliation.</param>
    /// <param name="operatorKey">Bathymetric delivery operator key.</param>
    /// <returns>200 on reconciliation, or a problem response if the delivery is no longer uncertain.</returns>
    [Authorize("productmanager:distribute")]
    [HttpPost("bathymetric/{datasetName}/exports/{exportId:guid}/deliveries/{deliveryId:guid}/reconcile")]
    public async Task<IActionResult> ReconcileDelivery(string datasetName, Guid exportId, Guid deliveryId,
        [FromBody] ReconcileBathymetricDeliveryRequest request, [FromServices] BathymetricSurfaceService catalogue, [FromServices] ProductExternalExportRepository repository,
        [FromServices] IOptionsMonitor<BathymetricSurfaceDeliveryOptions> deliveryOptions, CancellationToken cancellationToken,
        [FromHeader(Name = "X-ICENC-Operator-Key")] string? operatorKey = null) {
        if (!HasOperatorKey(deliveryOptions.CurrentValue.OperatorKey, operatorKey))
            return Forbid();
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || request.ReceivedByIcEnc is not bool received)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A dataset name and confirmed receipt result are required.");

        var name = catalogue.ResolveDataset(datasetName)?.DatasetName ?? datasetName;
        var current = (await repository.GetCurrentAsync(name, BathymetricSurfaceService.Specification, cancellationToken)).SingleOrDefault();
        if (current is null || current.ExportId != exportId || current.DeliveryId != deliveryId
            || current.Status != ExternalProductExportStatus.DeliveryNeedsReview
            || current.DeliveryMode != ProductCatalogue.Contracts.SendToIcEncMode.Live
            || !await _deliveryRepository!.ReconcileAsync(deliveryId, received, User.Identity?.Name, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken))
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The active bathymetric delivery is not eligible for reconciliation.");

        return Ok();
    }

    /// <summary>Records an independently verified result for an orphaned live delivery reserved by a terminal job.</summary>
    [Authorize("productmanager:distribute")]
    [HttpPost("bathymetric/{datasetName}/exports/{exportId:guid}/deliveries/{deliveryId:guid}/reconcile-orphan")]
    public async Task<IActionResult> ReconcileOrphanedDelivery(string datasetName, Guid exportId, Guid deliveryId,
        [FromBody] ReconcileOrphanedBathymetricDeliveryRequest request, [FromServices] BathymetricSurfaceService catalogue, [FromServices] ProductExternalExportRepository repository,
        [FromServices] IOptionsMonitor<BathymetricSurfaceDeliveryOptions> deliveryOptions, CancellationToken cancellationToken,
        [FromHeader(Name = "X-ICENC-Operator-Key")] string? operatorKey = null) {
        if (!HasOperatorKey(deliveryOptions.CurrentValue.OperatorKey, operatorKey))
            return Forbid();
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || exportId == Guid.Empty || deliveryId == Guid.Empty ||
            request.ReceivedByIcEnc is not bool received || request.WorkerStopped != true ||
            string.IsNullOrWhiteSpace(request.JobId) || string.IsNullOrWhiteSpace(request.EvidenceReference) ||
            request.EvidenceReference.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.' or '#' or '/')))
            return BadRequest("Provide the original job, confirmed provider outcome, stopped worker and an opaque evidence reference.");

        // Use the state store only as additional proof. An operator must also confirm the worker is stopped
        // and obtain independent evidence for the exact remote handoff before releasing the reservation.
        if (!Guid.TryParse(request.JobId, out var jobId) || !await jobs.IsTerminalPublicationAsync(jobId, cancellationToken))
            return Conflict("The original publication job must have a terminal state.");

        return await repository.ReconcileOrphanedAsync(datasetName, BathymetricSurfaceService.Specification, exportId, deliveryId,
            request.JobId, received, request.EvidenceReference, User.Identity?.Name, cancellationToken) ? Ok() : Conflict();
    }

    /// <summary>Checks the live delivery key against a fixed-length digest.</summary>
    /// <param name="configured">Key supplied by the bathymetric delivery configuration.</param>
    /// <param name="provided">Key supplied by the request header.</param>
    /// <returns>Whether the two non-empty keys match.</returns>
    private static bool HasOperatorKey(string? configured, string? provided) =>
        !string.IsNullOrWhiteSpace(configured) && !string.IsNullOrWhiteSpace(provided)
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(configured)), SHA256.HashData(Encoding.UTF8.GetBytes(provided)));

    /// <summary>Reads a file only after checking the producer's filename and size against this endpoint's contract.</summary>
    /// <param name="file">File supplied by the multipart binder.</param>
    /// <param name="extension">Required filename extension.</param>
    /// <param name="limit">Maximum allowed size in bytes.</param>
    /// <param name="token">Cancels the file read.</param>
    /// <returns>File bytes or null when the optional part is missing.</returns>
    /// <exception cref="InvalidDataException">The supplied file is empty, oversized or has the wrong extension.</exception>
}
