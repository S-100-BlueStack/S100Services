using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Production;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Maps conditional package commands to a job location or a completed synchronous operation.</summary>
[ApiController]
public abstract class PackageOperationController(PackageWorkflow workflow) : ControllerBase
{
    protected PackageWorkflow Workflow { get; } = workflow;
    protected const string Header = "X-Action-Snapshot";
    protected async Task<IActionResult> Apply(string packageName, PackageAction command, string snapshot, CancellationToken token, DeliveryNotice? notice = null, bool manual = false) {
        if (string.IsNullOrWhiteSpace(snapshot)) return StatusCode(428);
        var actor = User.FindFirstValue(ClaimTypes.PrimarySid) ?? User.Identity!.Name ?? throw new UnauthorizedAccessException();
        var job = await Workflow.Command(packageName, command, snapshot, actor, token, notice, manual);
        return job.HasValue ? Accepted($"/jobs/{job}", new { jobId = job }) : NoContent();
    }
}

/// <summary>Persistent package membership, controls and conditional operator actions.</summary>
[Route("packages"), Authorize("productmanager:access")]
public sealed class PackageController(PackageWorkflow workflow) : PackageOperationController(workflow)
{
    /// <summary>Includes idle packages that have never been exported.</summary>
    [HttpGet]
    public Task<Package[]> List(CancellationToken token) => Workflow.Packages(null, token);

    /// <summary>Use the returned actionSnapshot in the X-Action-Snapshot header for a command.</summary>
    [HttpGet("{packageName}")]
    public async Task<ActionResult<Package>> Get(string packageName, CancellationToken token) =>
        (await Workflow.Packages(packageName, token)).SingleOrDefault() is { } p ? Ok(p) : NotFound();

    /// <summary>Stop admission while retaining observations and candidates.</summary>
    [HttpPut("{packageName}/hold"), Authorize("productmanager:manage")]
    public Task<IActionResult> Hold(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.Hold, snapshot, token);

    /// <summary>Release the entire package for production.</summary>
    [HttpDelete("{packageName}/hold"), Authorize("productmanager:manage")]
    public Task<IActionResult> Release(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.Release, snapshot, token);

    /// <summary>Retire unprotected current candidates while retaining pending source evidence.</summary>
    [HttpPut("{packageName}/discard"), Authorize("productmanager:manage")]
    public Task<IActionResult> Discard(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.Discard, snapshot, token);
}