using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.BathymetricSurfaces;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Recovers exact accepted standalone products without redistributing them.</summary>
[ApiController]
[Authorize("productmanager:manage")]
public sealed class BathymetricRegistrationController(BathymetricSurfaceService surfaces, AcceptedBathymetricPublicationWorkflow registration) : ControllerBase
{
    /// <summary>Requeues incomplete authoritative registration for the current accepted S-102 candidate.</summary>
    /// <param name="datasetName">Canonical standalone dataset name.</param>
    /// <param name="productSpecification">Must identify S-102.</param>
    /// <param name="token">Cancels the request before queue admission commits.</param>
    /// <returns>The recovery job, or a conflict if exact acceptance or recovery eligibility cannot be established.</returns>
    [HttpPost("datasets/{datasetName}/registration/retry")]
    public async Task<IActionResult> RetryAsync(string datasetName, [FromQuery, Required] string productSpecification, CancellationToken token) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) || specification != ProductSpecification.S102 ||
            !BathymetricSurfaceService.IsDatasetName(datasetName)) return BadRequest("Provide a valid S-102 dataset identity.");
        if (surfaces.ResolveDataset(datasetName) is not { } product) return NotFound();
        return await registration.RetryAsync(product.DatasetName, enqueue: true, token) is Guid id
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, datasetName = product.DatasetName })
            : Conflict("The accepted S-102 dataset is not eligible for registration recovery.");
    }
}
