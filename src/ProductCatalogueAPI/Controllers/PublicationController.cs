using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Contracts;
using System.Security.Cryptography;
using System.Text;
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
    /// <summary>Queues the current package only when every required member is ready for distribution.</summary>
    /// <param name="datasetName">Name of either ENC member or the S-102 dataset.</param>
    /// <param name="productSpecification">Optional exact specification of the requested dataset.</param>
    /// <param name="token">Cancels package and candidate reads before queue admission.</param>
    /// <returns>HTTP 202 with the publication job, or HTTP 409 when any member is unavailable.</returns>
    [HttpPut("{datasetName}")]
    public async Task<IActionResult> PublishAsync(string datasetName, CancellationToken token,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] PublishDatasetRequest? request = null, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName))
            return BadRequest("Provide a valid dataset name.");
        if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
            return BadRequest("productSpecification must be S-57, S-101 or S-102.");
        var product = ExportProductResolver.Resolve(catalogue, datasetName, selectedSpecification);
        if (product is null)
            return NotFound();
        var settings = Profile(product.ProductSpecification);
        if (AccessFailure(settings) is { } failure)
            return failure;
        if (product.ProductSpecification == ProductSpecification.S102) {
            var track = await products.GetTrackAsync(product.DatasetName, product.ProductSpecification, token);
            if (track is not { IsManuallyFrozen: false, CandidateEdition: > 0, CandidateUpdate: 0, State: ProductState.ReadyForDistribution } ||
                await products.GetLatestRevisionIdAsync(track.Id, token) is not Guid revision ||
                request?.RevisionId is Guid expectedRevision && revision != expectedRevision)
                return Conflict("The selected bathymetric candidate is unavailable.");
            var id = await publication.QueueBathymetricAsync(new(product.DatasetName, product.ProductSpecification,
                track.CandidateEdition.Value, 0, revision), track.PublishedEdition, settings.Mode, token);
            return AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id });
        }
        if (product.ProductSpecification is not (ProductSpecification.S101 or ProductSpecification.S57))
            return BadRequest("Publication is supported for ENC products.");
        var package = await packages.GetCurrentForDatasetAsync(product.DatasetName, product.ProductSpecification, token);
        if (package is null || request?.PackageId is Guid expectedPackage && package.Id != expectedPackage || package.IsPaused || package.S101Discarded || package.S57Discarded || !string.IsNullOrWhiteSpace(package.ErrorMessage))
            return Conflict("The current source package is unavailable.");

        var members = new List<EncPackageSendMember>(2);
        foreach (var (name, specification) in new[] {
            (package.SourceDatasetName, ProductSpecification.S101), (package.S57DatasetName, ProductSpecification.S57)
        }) {
            if (name is null)
                continue;
            var track = await products.GetTrackAsync(name, specification, token);
            if (track is not { IsManuallyFrozen: false, CandidateEdition: > 0, CandidateUpdate: >= 0 and <= 999,
                State: ProductState.ReadyForDistribution } ||
                await products.GetLatestRevisionIdAsync(track.Id, token) is not Guid revisionId)
                return Conflict("Every required package member must be ready for distribution.");
            members.Add(new(name, specification, track.CandidateEdition.Value, track.CandidateUpdate.Value, revisionId));
        }
        // The worker reservation repeats these checks under SQL locks before creating any delivery.
        var jobId = await publication.QueuePairAsync(package.SourceDatasetName, package.Id, members.ToArray(), token, settings.Mode);
        return AcceptedAtRoute(JobsController.StatusRoute, new { id = jobId }, new { jobId });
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
            request.JobId == Guid.Empty || request.DeliveryId == Guid.Empty || request.RevisionId == Guid.Empty ||
            request.EvidenceReference is not { Length: > 0 and <= 128 } ||
            request.EvidenceReference.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.' or '#' or '/')))
            return BadRequest("Provide the stopped worker, original delivery and revision IDs, and a verified intake outcome.");

        // A simulated handoff has no provider receipt. Only reset an interrupted attempt to ready.
        if (settings.Mode == SendToIcEncMode.Simulation && request.Received == true)
            return BadRequest("An interrupted simulation can only be reset as not delivered.");
        return await jobs.IsTerminalPublicationAsync(request.JobId, token) &&
            await deliveries.ReconcileOrphanedEncAsync(request.DeliveryId, request.RevisionId, request.JobId,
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
        return !string.IsNullOrEmpty(settings.OperatorKey) && !string.IsNullOrEmpty(provided) &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(settings.OperatorKey)),
                SHA256.HashData(Encoding.UTF8.GetBytes(provided))) ? null : Forbid();
    }
}

/// <summary>Pins an operator send to the exact package or standalone revision displayed.</summary>
public sealed record PublishDatasetRequest(Guid? PackageId, Guid? RevisionId);

/// <summary>Identifies a decision and its exact delivery and candidate version.</summary>
/// <param name="ProductSpecification">The IHO designation: S-57, S-101 or S-102.</param>
public sealed record DeliveryDecisionRequest(Guid DeliveryId, string ProductSpecification, int Edition, int Update,
    string Decision, string NoticeReference, string? Reason);

/// <summary>Identifies an ambiguous transfer and the independently verified outcome.</summary>
/// <param name="ProductSpecification">The IHO designation: S-57, S-101 or S-102.</param>
public sealed record TransferResolutionRequest(Guid JobId, Guid DeliveryId, Guid RevisionId, bool? Received, bool WorkerStopped, string EvidenceReference, string? ProductSpecification = null);
