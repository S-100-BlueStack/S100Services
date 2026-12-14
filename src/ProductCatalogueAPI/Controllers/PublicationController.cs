using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.OpenApi;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.ComponentModel.DataAnnotations;
using ProductCatalogueAPI.Services.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Services.BathymetricSurfaces;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Queues distributor delivery and accepts independently verified transport and decision evidence.</summary>
[ApiController]
[Authorize("productmanager:distribute")]
[Route("publication")]
public sealed class PublicationController(ScheduledPublication publication, IS128Catalogue catalogue, IEncPackageRepository packages,
    IProductWorkflowRepository products, IcEncAcknowledgementService decisions, IcEncDeliveryRepository deliveries,
    ScheduledJobRepository jobs, IOptionsMonitor<SendToIcEncOptions> options) : ControllerBase
{
    /// <summary>Queues delivery of the current ready ENC package or standalone S-102 dataset.</summary>
    /// <param name="datasetName">Canonical S-101 package name or exact S-102 dataset name.</param>
    /// <param name="productSpecification">S-101 for the complete ENC package; S-102 for bathymetry.</param>
    /// <param name="token">Cancels candidate reads before queue admission.</param>
    /// <param name="request">Optional observed ENC package build; omit for S-102.</param>
    /// <returns>HTTP 202 with the publication job, or HTTP 409 for a changed or ineligible candidate.</returns>
    [HttpPost("~/datasets/{datasetName}/publications")]
    public Task<IActionResult> PublishAsync(string datasetName, [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification, CancellationToken token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishPackageRequest? request = null) =>
        ProductSpecificationNames.TryParse(productSpecification, out var specification) ? specification switch {
            ProductSpecification.S101 => PublishPackageAsync(datasetName, token, request),
            ProductSpecification.S102 when request is null => PublishDatasetAsync(productSpecification, datasetName, token),
            ProductSpecification.S102 => Task.FromResult<IActionResult>(BadRequest("A standalone S-102 dataset has no package ID.")),
            _ => Task.FromResult<IActionResult>(BadRequest("productSpecification must be S-101 or S-102."))
        } : Task.FromResult<IActionResult>(BadRequest("productSpecification must be S-101 or S-102."));

    /// <summary>Queues delivery for the current build of the canonical ENC package.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="request">Optional precondition identifying the package build already observed by the caller.</param>
    /// <param name="token">Cancels candidate reads before queue admission.</param>
    /// <returns>HTTP 202 with the publication job, or HTTP 409 for a changed or ineligible build.</returns>
    private async Task<IActionResult> PublishPackageAsync(string packageName, CancellationToken token,
        PublishPackageRequest? request) {
        if (request?.PackageId == Guid.Empty || !ScheduledEncWorkflow.ValidName(packageName))
            return BadRequest("Provide a valid S-101 package name and, if supplied, a valid package ID.");
        var settings = Profile(ProductSpecification.S101);
        if (AccessFailure(settings) is { } failure)
            return failure;
        if (!catalogue.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (ExportProductResolver.Resolve(catalogue, packageName, ProductSpecification.S101) is not { } source)
            return NotFound();
        var package = await packages.GetCurrentForDatasetAsync(source.DatasetName, ProductSpecification.S101, token);
        if (package is null || request?.PackageId is Guid expectedPackage && package.Id != expectedPackage || !ProductActionService.PackageAllowsPublication(package))
            return Conflict("The selected package build changed or is unavailable.");

        var s101 = await products.GetTrackAsync(package.SourceDatasetName, ProductSpecification.S101, token);
        var s57 = package.S57DatasetName is { } mapped ? await products.GetTrackAsync(mapped, ProductSpecification.S57, token) : null;
        var outstanding = ProductActionService.PublicationMembers(package, s101, s57, settings.Mode);
        if (outstanding.Length == 0)
            return Conflict("The package has no eligible outstanding members or requires reconciliation or repair.");
        var members = outstanding.Select(track => new EncPackageSendMember(track.DatasetName, track.ProductSpecification,
            track.CandidateEdition!.Value, track.CandidateUpdate!.Value, track.LatestRevisionId!.Value)).ToArray();
        // The worker reservation repeats these checks under SQL locks before creating any delivery.
        var jobId = await publication.QueuePairAsync(package.SourceDatasetName, package.Id, members, token, settings.Mode);
        if (jobId is null) return Conflict("The package changed or another operation is pending.");
        return AcceptedAtRoute(JobsController.StatusRoute, new { id = jobId }, new { jobId, packageName = package.SourceDatasetName, packageId = package.Id });
    }

    /// <summary>Queues delivery of the current validated candidate for one standalone S-102 dataset.</summary>
    /// <param name="productSpecification">The standalone publication specification, S-102.</param>
    /// <param name="datasetName">The exact bathymetric dataset name in S-128.</param>
    /// <param name="token">Cancels candidate reads before queue admission.</param>
    /// <returns>HTTP 202 with the publication job, or HTTP 409 for an ineligible candidate.</returns>
    private async Task<IActionResult> PublishDatasetAsync(string productSpecification,
        string datasetName, CancellationToken token) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
            specification != ProductSpecification.S102 || !BathymetricSurfaceService.IsDatasetName(datasetName))
            return BadRequest("Provide a valid S-102 dataset identity.");
        var settings = Profile(ProductSpecification.S102);
        if (AccessFailure(settings) is { } failure)
            return failure;
        if (!catalogue.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (ExportProductResolver.Resolve(catalogue, datasetName, ProductSpecification.S102) is not { } product)
            return NotFound();

        var track = await products.GetTrackAsync(product.DatasetName, ProductSpecification.S102, token);
        if (track is null || !ProductActionService.CanPublishMember(track) || track.LatestRevisionId is not Guid revisionId ||
            await catalogue.ReadElectronicProductVersionAsync(product.DatasetName, "S102", token) is not { } current ||
            current.Edition != track.PublishedEdition || current.Update != 0)
            return Conflict("The current S-102 candidate is unavailable for distribution.");

        // The delivery job reserves the exact candidate and rechecks its ownership, version and state before handoff.
        var id = await publication.QueueBathymetricAsync(new(product.DatasetName, ProductSpecification.S102,
            track.CandidateEdition.Value, 0, revisionId), track.PublishedEdition, settings.Mode, token);
        if (id is null) return Conflict("The dataset changed or another operation is pending.");
        return AcceptedAtRoute(JobsController.StatusRoute, new { id }, new {
            jobId = id, datasetName = product.DatasetName, productSpecification = ProductSpecificationNames.S102
        });
    }

    /// <summary>Records the distributor's verified decision for an exact delivered revision.</summary>
    [HttpPut("{datasetName}/decision")]
    public async Task<IActionResult> DecisionAsync(string datasetName, DeliveryDecisionRequest request, CancellationToken token) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) ||
            !ProductSpecificationNames.TryParse(request.ProductSpecification, out var specification) ||
            specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102))
            return BadRequest();
        var settings = Profile(specification.Value);
        if (AccessFailure(settings) is { } failure)
            return failure;
        if (settings.Mode == SendToIcEncMode.Simulation)
            return Conflict("Simulation decisions are recorded automatically; external decisions require Live mode.");
        if (request.DeliveryId == Guid.Empty ||
            !(string.Equals(request.Decision, "Accepted", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(request.Decision, "Rejected", StringComparison.OrdinalIgnoreCase)))
            return BadRequest();

        var decision = Enum.Parse<IcEncDecision>(request.Decision, ignoreCase: true);
        try {
            var result = await decisions.RecordAsync(new(datasetName, specification.Value, request.Edition, request.Update,
                decision, request.NoticeReference, IcEncAcknowledgementSource.Manual, Reason: request.Reason, DeliveryId: request.DeliveryId), token);
            return result is null ? Conflict("The exact delivered candidate cannot accept this decision.") : Ok(result);
        }
        catch (ArgumentException) {
            return BadRequest("Provide the exact delivered version and a bounded notice reference.");
        }
    }

    /// <summary>Resolves an uncertain handoff after provider verification and confirmation that the original worker stopped.</summary>
    [HttpPut("{datasetName}/transfer")]
    public async Task<IActionResult> ResolveTransferAsync(string datasetName, TransferResolutionRequest request, CancellationToken token) {
        if (!ProductSpecificationNames.TryParse(request.ProductSpecification, out var specification) || specification == ProductSpecification.S122)
            return BadRequest("productSpecification must be S-57, S-101 or S-102.");
        var bathymetric = specification == ProductSpecification.S102;
        var settings = Profile(specification ?? ProductSpecification.S101);
        if (AccessFailure(settings) is { } failure)
            return failure;
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || !request.WorkerStopped || request.Received is null ||
            request.JobId == Guid.Empty || request.DeliveryId == Guid.Empty ||
            request.EvidenceReference is not { Length: > 0 and <= 128 } ||
            request.EvidenceReference.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.' or '#' or '/')))
            return BadRequest("Provide the stopped worker, original job and delivery IDs, and a verified intake outcome.");

        // A simulated handoff has no provider receipt. Only reset an interrupted attempt to ready.
        if (settings.Mode == SendToIcEncMode.Simulation && request.Received == true)
            return BadRequest("An interrupted simulation can only be reset as not delivered.");
        return await jobs.IsTerminalPublicationAsync(request.JobId, token) &&
            await deliveries.ReconcileOrphanedEncAsync(request.DeliveryId, request.JobId,
                request.Received.Value, request.EvidenceReference, User.Identity?.Name, token, datasetName, settings.Mode, bathymetric, specification)
            ? NoContent() : Conflict();
    }

    /// <summary>Resolves API approval rules for the exact product specification.</summary>
    private SendToIcEncOptions Profile(ProductSpecification specification) =>
        specification == ProductSpecification.S102 ? options.Get(SendToIcEncOptions.BathymetricSectionName) : options.CurrentValue;

    private IActionResult? AccessFailure(SendToIcEncOptions settings) {
        // The options validator restricts Simulation to Development; the Windows distribute policy still applies.
        if (settings.Mode == SendToIcEncMode.Simulation)
            return null;
        if (settings.Mode != SendToIcEncMode.Live)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var provided = Request.Headers["X-ICENC-Operator-Key"].ToString();
        return ProductActionService.PublicationAccess(settings, provided) ? null : Forbid();
    }
}

/// <summary>Optionally pins a publication request to the exact package build displayed.</summary>
/// <param name="PackageId">The active package snapshot ID observed by the operator.</param>
public sealed record PublishPackageRequest(Guid PackageId);

/// <summary>Identifies a decision and its exact delivery and candidate version.</summary>
/// <param name="ProductSpecification">The IHO designation: S-57, S-101 or S-102.</param>
public sealed record DeliveryDecisionRequest(Guid DeliveryId, string ProductSpecification, int Edition, int Update,
    string Decision, string NoticeReference, string? Reason);

/// <summary>Identifies an ambiguous transfer and the independently verified outcome.</summary>
/// <param name="ProductSpecification">The IHO designation: S-57, S-101 or S-102.</param>
public sealed record TransferResolutionRequest(Guid JobId, Guid DeliveryId, bool? Received, bool WorkerStopped, string EvidenceReference, string? ProductSpecification = null);
