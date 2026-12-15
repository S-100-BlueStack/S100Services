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
    IProductWorkflowRepository products, IcEncAcknowledgementService decisions, IOptionsMonitor<SendToIcEncOptions> options) : ControllerBase
{
    /// <summary>Queues delivery of the current ready ENC package or standalone S-102 dataset.</summary>
    /// <param name="datasetName">Canonical S-101 package name or exact S-102 dataset name.</param>
    /// <param name="productSpecification">S-101 for the complete ENC package; S-102 for bathymetry.</param>
    /// <param name="token">Cancels candidate reads before queue admission.</param>
    /// <param name="request">Optional observed ENC package build; omit for S-102.</param>
    /// <param name="snapshot">X-Action-Snapshot from the observed candidate. Rejection acknowledgement uses exact delivery IDs instead.</param>
    /// <returns>HTTP 202 with the publication job, or HTTP 409 for a changed or ineligible candidate.</returns>
    [HttpPost("~/datasets/{datasetName}/publications")]
    public Task<IActionResult> PublishAsync(string datasetName, [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification, CancellationToken token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishPackageRequest? request = null, [FromHeader(Name = ActionSnapshot.Header)] string? snapshot = null) =>
        ProductSpecificationNames.TryParse(productSpecification, out var specification) ? specification switch {
            ProductSpecification.S101 => PublishPackageAsync(datasetName, token, request, snapshot ?? ""),
            ProductSpecification.S102 when request is null => PublishDatasetAsync(productSpecification, datasetName, token, snapshot ?? ""),
            ProductSpecification.S102 => Task.FromResult<IActionResult>(BadRequest("A standalone S-102 dataset has no package ID.")),
            _ => Task.FromResult<IActionResult>(BadRequest("productSpecification must be S-101 or S-102."))
        } : Task.FromResult<IActionResult>(BadRequest("productSpecification must be S-101 or S-102."));

    /// <summary>Queues delivery for the current build of the canonical ENC package.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="request">Optional precondition identifying the package build already observed by the caller.</param>
    /// <param name="token">Cancels candidate reads before queue admission.</param>
    /// <returns>HTTP 202 with the publication job, or HTTP 409 for a changed or ineligible build.</returns>
    private async Task<IActionResult> PublishPackageAsync(string packageName, CancellationToken token,
        PublishPackageRequest? request, string snapshot) {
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
        if (snapshot != ActionSnapshot.Package(package.Id, s101?.LatestRevisionId, s57?.LatestRevisionId))
            return Conflict("Refresh the package and confirm the current candidates.");
        if (outstanding.Length == 0 || !await publication.CanPublishAsync(package, s101, s57, token))
            return Conflict("The package has no eligible outstanding members or requires reconciliation or repair.");
        var members = outstanding.Select(track => new EncPackageSendMember(track.DatasetName, track.ProductSpecification,
            track.CandidateEdition!.Value, track.CandidateUpdate!.Value, track.LatestRevisionId!.Value)).ToArray();
        // The worker reservation repeats these checks under SQL locks before creating any delivery.
        var jobId = await publication.QueuePairAsync(package.SourceDatasetName, package.Id, members, token, settings.Mode, snapshot);
        if (jobId is null) return Conflict("The package changed or another operation is pending.");
        return AcceptedAtRoute(JobsController.StatusRoute, new { id = jobId }, new { jobId, packageName = package.SourceDatasetName, packageId = package.Id });
    }

    /// <summary>Queues delivery of the current validated candidate for one standalone S-102 dataset.</summary>
    /// <param name="productSpecification">The standalone publication specification, S-102.</param>
    /// <param name="datasetName">The exact bathymetric dataset name in S-128.</param>
    /// <param name="token">Cancels candidate reads before queue admission.</param>
    /// <returns>HTTP 202 with the publication job, or HTTP 409 for an ineligible candidate.</returns>
    private async Task<IActionResult> PublishDatasetAsync(string productSpecification,
        string datasetName, CancellationToken token, string snapshot) {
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
        if (track is null || snapshot != ActionSnapshot.Dataset(track.LatestRevisionId) || !ProductActionService.CanPublishMember(track) || track.LatestRevisionId is not Guid revisionId ||
            await catalogue.ReadElectronicProductVersionAsync(product.DatasetName, "S102", token) is not { } current ||
            current.Edition != track.PublishedEdition || current.Update != 0 || track.PublishedUpdate != 0)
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
    /// <param name="datasetName">Exact delivered dataset name.</param>
    /// <param name="productSpecification">Exact delivered IHO specification.</param>
    /// <param name="request">Independently verified external decision and delivery identity.</param>
    /// <param name="token">Cancels decision persistence.</param>
    /// <returns>HTTP 200 for a recorded or replayed decision, or HTTP 409 for conflicting evidence.</returns>
    [HttpPut("~/datasets/{datasetName}/publications/acknowledge")]
    public async Task<IActionResult> AcknowledgeAsync(string datasetName, [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification, DeliveryDecisionRequest request, CancellationToken token) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) ||
            !ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
            specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102))
            return BadRequest();
        if (request.DeliveryId == Guid.Empty ||
            !(string.Equals(request.Decision, "Accepted", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(request.Decision, "Rejected", StringComparison.OrdinalIgnoreCase)))
            return BadRequest();

        var decision = Enum.Parse<IcEncDecision>(request.Decision, ignoreCase: true);
        try {
            var result = await decisions.RecordAsync(new(datasetName, specification.Value, request.Edition, request.Update,
                decision, request.NoticeReference, IcEncAcknowledgementSource.Manual, Reason: request.Reason, DeliveryId: request.DeliveryId, VerifiedBy: User.FindFirst(System.Security.Claims.ClaimTypes.PrimarySid)?.Value ?? User.Identity?.Name), token);
            return result is null ? Conflict("The exact delivered candidate cannot accept this decision.") : Ok(result);
        }
        catch (ArgumentException) {
            return BadRequest("Provide the exact delivered version and a bounded notice reference.");
        }
    }

    /// <summary>Resolves API approval rules for the exact product specification.</summary>
    private SendToIcEncOptions Profile(ProductSpecification specification) =>
        specification == ProductSpecification.S102 ? options.Get(SendToIcEncOptions.BathymetricSectionName) : options.CurrentValue;

    /// <summary>Rejects new distribution if the configured transport is disabled or unsupported.</summary>
    private IActionResult? AccessFailure(SendToIcEncOptions settings) => ProductActionService.PublicationAccess(settings)
        ? null : StatusCode(StatusCodes.Status503ServiceUnavailable);
}

/// <summary>Optionally pins a publication request to the exact package build displayed.</summary>
/// <param name="PackageId">The active package snapshot ID observed by the operator.</param>
public sealed record PublishPackageRequest(Guid PackageId);

/// <summary>Identifies a decision and its exact delivery and candidate version.</summary>
/// <param name="DeliveryId">Exact delivery to which the provider notice applies.</param>
/// <param name="Edition">Delivered edition number.</param>
/// <param name="Update">Delivered update number.</param>
/// <param name="Decision">Accepted or Rejected.</param>
/// <param name="NoticeReference">Reference to independently verified provider evidence.</param>
/// <param name="Reason">Optional rejection reason.</param>
public sealed record DeliveryDecisionRequest(Guid DeliveryId, int Edition, int Update,
    string Decision, string NoticeReference, string? Reason);
