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
    /// <summary>Queues detected export work for an ENC package (S-101) or standalone S-102 dataset.</summary>
    /// <param name="datasetName">Canonical S-101 package name or exact S-102 dataset name.</param>
    /// <param name="productSpecification">S-101 for the complete ENC package; S-102 for bathymetry.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>The admitted job, or HTTP 409 when detected work cannot be reserved.</returns>
    [HttpPost("datasets/{datasetName}/exports")]
    public Task<IActionResult> ExportAsync(string datasetName, [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification, CancellationToken token) =>
        QueueAsync(datasetName, productSpecification, manual: false, token);

    /// <summary>Starts a Development-only export without detector evidence, preserving other admission safeguards.</summary>
    /// <param name="datasetName">Canonical S-101 package name or exact S-102 dataset name.</param>
    /// <param name="productSpecification">S-101 for the complete ENC package; S-102 for bathymetry.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>The admitted job, or HTTP 404 outside Development.</returns>
    [HttpPost("datasets/{datasetName}/exports/dry-run")]
    public Task<IActionResult> DryRunAsync(string datasetName, [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification, CancellationToken token) =>
        environment.IsDevelopment() ? QueueAsync(datasetName, productSpecification, manual: true, token) : Task.FromResult<IActionResult>(NotFound());

    /// <summary>Dispatches by specification without allowing an S-57 member to bypass its ENC package.</summary>
    private Task<IActionResult> QueueAsync(string datasetName, string productSpecification, bool manual, CancellationToken token) =>
        ProductSpecificationNames.TryParse(productSpecification, out var specification) ? specification switch {
            ProductSpecification.S101 => QueuePackageAsync(datasetName, manual, token),
            ProductSpecification.S102 => QueueDatasetAsync(productSpecification, datasetName, manual, token),
            _ => Task.FromResult<IActionResult>(BadRequest("productSpecification must be S-101 or S-102."))
        } : Task.FromResult<IActionResult>(BadRequest("productSpecification must be S-101 or S-102."));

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
