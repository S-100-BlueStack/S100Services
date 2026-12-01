using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Starts technical validation for one immutable, currently eligible candidate.</summary>
[ApiController]
[Route("validation")]
[Authorize("productmanager:access")]
public sealed class ValidationController(ScheduledJobRepository jobs, EncCatalogueVersionFence versions, IProductWorkflowRepository workflows) : ControllerBase
{
    /// <summary>Queues validation of the selected S-101 candidate or the latest exact revision when none is specified.</summary>
    [HttpPost("{datasetName}")]
    [Authorize("productmanager:manage")]
    public async Task<IActionResult> QueueAsync(string datasetName, ValidationRequest request, CancellationToken token) {
        if (!string.Equals(request.ProductSpecification, "S101", StringComparison.OrdinalIgnoreCase))
            return BadRequest("Technical validation is supported for S-101 candidates.");
        var track = await workflows.GetTrackAsync(datasetName, ProductSpecification.S101, token);
        var revision = request.RevisionId ?? (track is null ? null : await workflows.GetLatestRevisionIdAsync(track.Id, token));
        if (track is null || revision is not Guid revisionId || await jobs.FindEncExportAsync(revisionId, token) is not Guid export ||
            await jobs.ReadEncPlanAsync(export, token) is not { } plan)
            return NotFound();
        if (!await versions.IsCurrentAsync(export, plan, token))
            return Conflict("The selected candidate no longer matches S-128.");

        var id = await jobs.QueueValidationAsync(export, track.DatasetName, revisionId, token);
        return id is Guid job ? Accepted($"validation/{job:D}", new { jobId = job }) : Conflict("The exact candidate cannot be validated.");
    }

    /// <summary>Returns execution status for a technical validation job.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ScheduledJobStatus>> Status(Guid id, CancellationToken token) =>
        await jobs.GetAsync(id, token) is { JobType: ScheduledJobType.ValidateEncMember } status ? Ok(status) : NotFound();
}

/// <summary>Identifies the specification and optional immutable candidate revision to validate.</summary>
public sealed record ValidationRequest(string ProductSpecification, Guid? RevisionId);
