using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Starts API-owned export workflows using the current S-128 mapping.</summary>
/// <param name="products">Authoritative catalogue used to resolve the requested source.</param>
/// <param name="exports">API-owned export admission workflow.</param>
/// <param name="logger">Reports accepted export requests with their queue identifier.</param>
[Authorize("productmanager:manage")]
[ApiController]
[Route("export")]
public sealed class ExportController(IS128Catalogue products, ScheduledEncWorkflow exports, ILogger<ExportController> logger) : ControllerBase
{
    /// <summary>Queues a new ENC source snapshot, or returns an already active snapshot job.</summary>
    /// <param name="datasetName">Name of the S-101 source or its uniquely mapped S-57 member.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>HTTP 202 with the job, or HTTP 409 when the current package cannot be reserved.</returns>
    [HttpPost("{datasetName}")]
    public async Task<IActionResult> NewExport(string datasetName, CancellationToken token, [FromServices] ScheduledBathymetricWorkflow bathymetry, [FromServices] TimeProvider clock) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName))
            return BadRequest("Provide a valid dataset name.");
        var product = ExportProductResolver.Resolve(products, datasetName);
        if (product is null)
            return NotFound();
        if (product.ProductSpecification == ProductSpecification.S102) {
            if (!products.IsAvailable)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            var exportId = await bathymetry.QueueExportAsync(product.DatasetName, clock.GetUtcNow(), token);
            return AcceptedAtRoute(JobsController.StatusRoute, new { id = exportId }, new { jobId = exportId, datasetName = product.DatasetName });
        }
        if (!ScheduledEncWorkflow.ValidName(datasetName))
            return BadRequest("Provide a valid ENC dataset name.");
        if (product.ProductSpecification is not (ProductSpecification.S101 or ProductSpecification.S57))
            return BadRequest("Export execution is available for S-101 and its mapped S-57 products.");
        var source = ExportProductResolver.ResolveEncSource(products, product);
        if (source is null)
            return Conflict("The selected S-57 product requires one exact S-101 source mapping.");
        var job = await exports.QueueManualAsync(source, token, product.ProductSpecification == ProductSpecification.S57 ? product.DatasetName : null);
        if (job is not Guid id)
            return Conflict("The package or its mapped member is unavailable.");
        logger.LogInformation("API accepted export request. JobId: {JobId}. DatasetName: {DatasetName}.", id, source);
        return AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, datasetName = source, requestedDatasetName = datasetName });
    }
}
