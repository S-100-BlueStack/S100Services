using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Export;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Starts export workflows for ENC packages and standalone bathymetric datasets.</summary>
/// <param name="catalogue">Authoritative S-128 catalogue for resolving export identities.</param>
/// <param name="enc">Admission workflow for shared ENC snapshots.</param>
/// <param name="bathymetry">Admission workflow for standalone S-102 datasets.</param>
/// <param name="environment">Host environment that controls Development-only test exports.</param>
[ApiController]
[Authorize("productmanager:manage")]
public sealed class ExportController(IS128Catalogue catalogue, ScheduledEncWorkflow enc, ScheduledBathymetricWorkflow bathymetry,
    IWebHostEnvironment environment) : ControllerBase
{
    /// <summary>Queues or returns the detected export for the canonical S-101 package name.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>The admitted job, or HTTP 409 when detected work cannot be reserved.</returns>
    [HttpPost("packages/{packageName}/exports")]
    public Task<IActionResult> ExportPackageAsync(string packageName, CancellationToken token) =>
        QueuePackageAsync(packageName, manual: false, token);

    /// <summary>Starts a Development test export of the selected ENC package without detector evidence.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>The admitted job, or HTTP 404 outside Development.</returns>
    [HttpPost("packages/{packageName}/exports/dry-run")]
    public Task<IActionResult> DryRunPackageAsync(string packageName, CancellationToken token) =>
        environment.IsDevelopment() ? QueuePackageAsync(packageName, manual: true, token) : Task.FromResult<IActionResult>(NotFound());

    /// <summary>Queues or returns the detected export for one standalone S-102 dataset.</summary>
    /// <param name="productSpecification">The standalone export specification, S-102.</param>
    /// <param name="datasetName">The exact bathymetric dataset name in S-128.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>The admitted job, or HTTP 409 when detected work cannot be reserved.</returns>
    [HttpPost("datasets/{datasetName}/exports")]
    public Task<IActionResult> ExportDatasetAsync([FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S102)] string productSpecification,
        string datasetName, CancellationToken token) =>
        QueueDatasetAsync(productSpecification, datasetName, manual: false, token);

    /// <summary>Starts a Development test export of one standalone S-102 dataset without detector evidence.</summary>
    /// <param name="productSpecification">The standalone export specification, S-102.</param>
    /// <param name="datasetName">The exact bathymetric dataset name in S-128.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>The admitted job, or HTTP 404 outside Development.</returns>
    [HttpPost("datasets/{datasetName}/exports/dry-run")]
    public Task<IActionResult> DryRunDatasetAsync([FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S102)] string productSpecification,
        string datasetName, CancellationToken token) =>
        environment.IsDevelopment() ? QueueDatasetAsync(productSpecification, datasetName, manual: true, token) : Task.FromResult<IActionResult>(NotFound());

    /// <summary>Resolves the package from its canonical source without accepting member aliases.</summary>
    private async Task<IActionResult> QueuePackageAsync(string packageName, bool manual, CancellationToken token) {
        if (!ScheduledEncWorkflow.ValidName(packageName))
            return BadRequest("Provide the S-101 source dataset name as the package name.");
        if (!catalogue.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (ExportProductResolver.Resolve(catalogue, packageName, ProductSpecification.S101) is not { } source)
            return NotFound();
        var job = await enc.QueueExportAsync(source.DatasetName, manual, token);
        return job is Guid id
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, packageName = source.DatasetName })
            : Conflict(manual ? "The package is unavailable for a test export." : "No eligible detected ENC changes are pending.");
    }

    /// <summary>Admits independently tracked bathymetric work using the exact catalogue identity.</summary>
    private async Task<IActionResult> QueueDatasetAsync(string productSpecification, string datasetName, bool manual, CancellationToken token) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
            specification != ProductSpecification.S102 || !BathymetricSurfaceService.IsDatasetName(datasetName))
            return BadRequest("Provide a valid S-102 dataset identity.");
        if (!catalogue.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (ExportProductResolver.Resolve(catalogue, datasetName, ProductSpecification.S102) is not { } product)
            return NotFound();
        var job = await bathymetry.QueueExportAsync(product.DatasetName, manual, token);
        return job is Guid id
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, datasetName = product.DatasetName, productSpecification = ProductSpecificationNames.S102 })
            : Conflict(manual ? "The bathymetric dataset is unavailable for a test export." : "No eligible detected bathymetric changes are pending.");
    }
}
