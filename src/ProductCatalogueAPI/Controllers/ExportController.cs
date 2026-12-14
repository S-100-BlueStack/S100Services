using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Contracts;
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
    /// <summary>Queues or returns an export backed by a detector observation for a dataset with changes pending.</summary>
    /// <param name="datasetName">S-101 source, uniquely mapped S-57 member, or S-102 dataset.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <param name="bathymetry">Schedules work backed by a bathymetric detector receipt.</param>
    /// <param name="productSpecification">Optional exact specification of the requested dataset.</param>
    /// <returns>HTTP 202 with the job or HTTP 409 when detected work cannot be reserved.</returns>
    [HttpPost("{datasetName}")]
    public Task<IActionResult> NewExport(string datasetName, CancellationToken token, [FromServices] ScheduledBathymetricWorkflow bathymetry,
        [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) =>
        QueueAsync(datasetName, productSpecification, bathymetry, manual: false, token);

    /// <summary>Starts a test export without requiring a detector receipt in Development.</summary>
    /// <remarks>Creates real candidates and artifacts in the configured test system. Holds and active or protected candidates still apply.</remarks>
    /// <param name="datasetName">S-101 source, uniquely mapped S-57 member, or S-102 dataset.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <param name="bathymetry">Schedules the external S-102 producer when applicable.</param>
    /// <param name="environment">Host environment used to restrict this endpoint to Development.</param>
    /// <param name="productSpecification">Optional exact specification of the requested dataset.</param>
    /// <returns>HTTP 202 with the job or HTTP 404 outside Development.</returns>
    [HttpPost("{datasetName}/dry-run")]
    public Task<IActionResult> DryRun(string datasetName, CancellationToken token, [FromServices] ScheduledBathymetricWorkflow bathymetry,
        [FromServices] IWebHostEnvironment environment, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string? productSpecification = null) =>
        environment.IsDevelopment() ? QueueAsync(datasetName, productSpecification, bathymetry, manual: true, token) : Task.FromResult<IActionResult>(NotFound());

    /// <summary>Resolves the canonical product before asking its workflow to admit the request.</summary>
    private async Task<IActionResult> QueueAsync(string datasetName, string? productSpecification, ScheduledBathymetricWorkflow bathymetry, bool manual, CancellationToken token) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName))
            return BadRequest("Provide a valid dataset name.");
        if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification) || selectedSpecification == ProductSpecification.S122)
            return BadRequest("productSpecification must be S-57, S-101 or S-102.");
        if (!products.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var product = ExportProductResolver.Resolve(products, datasetName, selectedSpecification);
        if (product is null)
            return NotFound();
        if (product.ProductSpecification == ProductSpecification.S102) {
            var exportId = await bathymetry.QueueExportAsync(product.DatasetName, manual, token);
            return exportId is Guid jobId
                ? AcceptedAtRoute(JobsController.StatusRoute, new { id = jobId }, new { jobId, datasetName = product.DatasetName })
                : Conflict(manual ? "The bathymetric dataset is unavailable for a test export." : "No eligible detected bathymetric changes are pending.");
        }
        if (!ScheduledEncWorkflow.ValidName(datasetName))
            return BadRequest("Provide a valid ENC dataset name.");
        if (product.ProductSpecification is not (ProductSpecification.S101 or ProductSpecification.S57))
            return BadRequest("Export execution is available for S-101 and its mapped S-57 products.");
        var source = ExportProductResolver.ResolveEncSource(products, product);
        if (source is null)
            return Conflict("The selected S-57 product requires one exact S-101 source mapping.");
        var job = await exports.QueueExportAsync(source, product.ProductSpecification == ProductSpecification.S57 ? product.DatasetName : null, manual, token);
        if (job is not Guid id)
            return Conflict(manual ? "The package is unavailable for a test export." : "No eligible detected ENC changes are pending.");
        logger.LogInformation("API accepted export request. JobId: {JobId}. DatasetName: {DatasetName}.", id, source);
        return AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, datasetName = source, requestedDatasetName = datasetName });
    }
}
