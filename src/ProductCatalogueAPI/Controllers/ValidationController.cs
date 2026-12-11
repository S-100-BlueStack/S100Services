using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Starts technical validation for one immutable, currently eligible candidate.</summary>
[ApiController]
[Route("validation")]
[Authorize("productmanager:access")]
public sealed class ValidationController(ScheduledJobRepository jobs, EncCatalogueVersionFence versions, IProductWorkflowRepository workflows, IS128Catalogue catalogue) : ControllerBase
{
    /// <summary>Queues validation of the current S-101 candidate for either ENC member.</summary>
    /// <param name="datasetName">Name of the source or its uniquely mapped S-57 member.</param>
    /// <param name="token">Cancels admission before commit.</param>
    /// <returns>HTTP 202 with the job, or HTTP 409 if the exact current candidate cannot be validated.</returns>
    [HttpPut("{datasetName}")]
    [Authorize("productmanager:manage")]
    public async Task<IActionResult> QueueAsync(string datasetName, CancellationToken token) {
        if (!ScheduledEncWorkflow.ValidName(datasetName))
            return BadRequest("Provide a valid dataset name.");
        var product = ExportProductResolver.Resolve(catalogue, datasetName);
        if (product is null)
            return NotFound();
        if (product.ProductSpecification is not (ProductSpecification.S101 or ProductSpecification.S57))
            return BadRequest("Technical validation is supported for S-101 candidates.");
        var source = ExportProductResolver.ResolveEncSource(catalogue, product);
        if (source is null)
            return Conflict("The selected S-57 product requires one exact S-101 source mapping.");
        var track = await workflows.GetTrackAsync(source, ProductSpecification.S101, token);
        if (track is not { State: ProductState.Exported } || !track.CandidateEdition.HasValue || !track.CandidateUpdate.HasValue ||
            await workflows.GetLatestRevisionIdAsync(track.Id, token) is not Guid revisionId ||
            await jobs.FindEncExportAsync(revisionId, token) is not Guid export ||
            await jobs.ReadEncPlanAsync(export, token) is not { } plan)
            return Conflict("Validation requires a current S-101 candidate in Exported state.");
        if (product.ProductSpecification == ProductSpecification.S57) {
            var pair = await jobs.ReadEncPairAsync(export, token);
            if (!pair.Any(member => member.Specification == "S57" && string.Equals(member.DatasetName, product.DatasetName, StringComparison.OrdinalIgnoreCase)))
                return Conflict("The current candidate does not belong to the requested mapped member.");
        }
        if (!await versions.IsCurrentAsync(export, plan, token))
            return Conflict("The selected candidate no longer matches S-128.");

        var id = await jobs.QueueValidationAsync(export, track.DatasetName, revisionId, token);
        return id is Guid job ? AcceptedAtRoute(JobsController.StatusRoute, new { id = job }, new { jobId = job }) : Conflict("The exact candidate cannot be validated.");
    }

}

