using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Starts technical validation for the current exported S-101 candidate.</summary>
/// <param name="jobs">Reads the compiler reservation and queues validation in the System database.</param>
/// <param name="versions">Checks the reservation against the current S-128 observation.</param>
/// <param name="workflows">Reads the current dataset track and its candidate.</param>
/// <param name="catalogue">Resolves exact S-101 dataset names against S-128.</param>
[ApiController]
[Authorize("productmanager:manage")]
public sealed class ValidationController(ScheduledJobRepository jobs, EncCatalogueVersionFence versions,
    IProductWorkflowRepository workflows, IS128Catalogue catalogue) : ControllerBase
{
    /// <summary>Queues validation of the current S-101 candidate in Exported state.</summary>
    /// <param name="productSpecification">The technical validation specification, S-101.</param>
    /// <param name="datasetName">The exact S-101 dataset name.</param>
    /// <param name="token">Cancels admission before commit.</param>
    /// <returns>HTTP 202 with the validation job, or HTTP 409 when the current candidate cannot be validated.</returns>
    [HttpPost("datasets/{datasetName}/validations")]
    public async Task<IActionResult> QueueAsync([FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S101)] string productSpecification,
        string datasetName, CancellationToken token) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
            specification != ProductSpecification.S101 || !ScheduledEncWorkflow.ValidName(datasetName))
            return BadRequest("Provide a valid S-101 dataset identity.");
        if (!catalogue.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (ExportProductResolver.Resolve(catalogue, datasetName, ProductSpecification.S101) is not { } product)
            return NotFound();

        var track = await workflows.GetTrackAsync(product.DatasetName, ProductSpecification.S101, token);
        if (track is not { State: ProductState.Exported, CandidateEdition: not null, CandidateUpdate: not null } ||
            await workflows.GetLatestRevisionIdAsync(track.Id, token) is not Guid revisionId ||
            await jobs.FindEncExportAsync(revisionId, token) is not Guid export ||
            await jobs.ReadEncPlanAsync(export, token) is not { Specification: "S101" } plan ||
            !string.Equals(plan.DatasetName, product.DatasetName, StringComparison.OrdinalIgnoreCase))
            return Conflict("Validation requires the current S-101 candidate in Exported state.");

        if (!await versions.IsCurrentAsync(export, plan, token))
            return Conflict("The selected candidate no longer matches S-128.");

        // Admission repeats the exact candidate and state checks under SQL locks.
        var id = await jobs.QueueValidationAsync(export, product.DatasetName, revisionId, token);
        return id is Guid job
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id = job }, new {
                jobId = job, datasetName = product.DatasetName, productSpecification = ProductSpecificationNames.S101
            })
            : Conflict("The current S-101 candidate changed or can no longer be validated.");
    }
}
