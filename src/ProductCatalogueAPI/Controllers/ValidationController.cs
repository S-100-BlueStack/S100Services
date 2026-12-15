using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Admits manual validation only after automatic infrastructure attempts are exhausted.</summary>
/// <param name="packages">Resolves the active canonical ENC package.</param>
/// <param name="versions">Checks current S-128 bases and transactional validation eligibility.</param>
[ApiController]
[Authorize("productmanager:access")]
[Authorize("productmanager:manage")]
public sealed class ValidationController(IEncPackageRepository packages, EncCatalogueVersionFence versions) : ControllerBase
{
    /// <summary>Queues validation of the stored S-101 exchange set after an exhausted infrastructure failure.</summary>
    /// <param name="datasetName">Canonical S-101 package name.</param>
    /// <param name="productSpecification">S-101 only; S-57 never enters technical validation.</param>
    /// <param name="token">Cancels admission before commit.</param>
    /// <param name="snapshot">X-Action-Snapshot from the observed candidate. Rejection acknowledgement uses exact delivery IDs instead.</param>
    /// <returns>HTTP 202 for a queued validation, or HTTP 409 when the current candidate is ineligible.</returns>
    [HttpPost("datasets/{datasetName}/validations")]
    public async Task<IActionResult> ValidateAsync(string datasetName, [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S101)] string productSpecification, CancellationToken token, [FromHeader(Name = ActionSnapshot.Header)] string? snapshot = null) {
        if (!ScheduledEncWorkflow.ValidName(datasetName) || !ProductSpecificationNames.TryParse(productSpecification, out var specification) || specification != ProductSpecification.S101)
            return BadRequest("Provide a canonical S-101 package name.");
        var package = await packages.GetCurrentForDatasetAsync(datasetName, ProductSpecification.S101, token);
        if (package is null)
            return Conflict("The selected package build is unavailable.");
        var jobId = await versions.RecoverValidationAsync(package.SourceDatasetName, package.Id, true, token, snapshot ?? "");
        return jobId is Guid id
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, packageName = package.SourceDatasetName })
            : Conflict("No exhausted validation matches the current S-128 bases and unprotected candidate.");
    }
}
