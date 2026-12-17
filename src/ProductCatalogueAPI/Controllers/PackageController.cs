using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Services.PackageManagement;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Read packages and start eligible production operations using the current package state.</summary>
[ApiController, Route("packages")]
public sealed class PackageController(PackageService packages) : ControllerBase
{
    /// <summary>Includes idle packages that have never been exported.</summary>
    [HttpGet, Authorize("productmanager:access")]
    public Task<Package[]> List(CancellationToken token) => packages.ListAsync(null, token);

    /// <summary>Read compact packages and cached WGS84 map footprints by primary specification.</summary>
    [HttpGet("map"), Authorize("productmanager:access")]
    public async Task<ActionResult<PackageMap[]>> Map([FromQuery, SwaggerAllowedValues("S-101", "S-102")] string productSpecification, CancellationToken token) =>
        productSpecification is "S-101" or "S-102" ? Ok(await packages.MapAsync(productSpecification, token)) : BadRequest();

    /// <summary>Read current products, candidates and available actions for the package.</summary>
    [HttpGet("{packageName}"), Authorize("productmanager:access")]
    public async Task<ActionResult<Package>> Get(string packageName, CancellationToken token) =>
        (await packages.ListAsync(packageName, token)).SingleOrDefault() is { } p ? Ok(p) : NotFound();

    /// <summary>Enqueue export work for eligible products in the package.</summary>
    [HttpPost("{packageName}/export"), Authorize("productmanager:manage"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> Export(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.Export, token);

    /// <summary>Development only. Create real test candidates without a detector observation.</summary>
    [HttpPost("{packageName}/export/dry-run"), Authorize("productmanager:manage")]
    public Task<IActionResult> DryRun(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.Export, token, manual: true);

    /// <summary>Enqueue technical validation for the eligible S-101 candidate.</summary>
    [HttpPost("{packageName}/validate"), Authorize("productmanager:access"), Authorize("productmanager:manage"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> Validate(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.Validate, token);

    /// <summary>Enqueue publication for ready products that still require delivery.</summary>
    [HttpPost("{packageName}/publish"), Authorize("productmanager:distribute"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> Publish(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.Publish, token);

    /// <summary>Enqueue catalogue registration for the accepted candidates.</summary>
    [HttpPost("{packageName}/catalogue"), Authorize("productmanager:access"), Authorize("productmanager:manage"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> CatalogueDataset(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.CatalogueDataset, token);

    /// <summary>Submit an independently verified live decision, or omit the body to close a rejected package after every transfer is resolved.</summary>
    [HttpPut("{packageName}/acknowledge"), Authorize("productmanager:distribute")]
    public Task<IActionResult> Acknowledge(string packageName, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeliveryNotice? notice, CancellationToken token) =>
        Apply(packageName, PackageAction.Acknowledge, token, notice);

    /// <summary>Stop admission while retaining observations and candidates.</summary>
    [HttpPut("{packageName}/hold"), Authorize("productmanager:access"), Authorize("productmanager:manage")]
    public Task<IActionResult> Hold(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.Hold, token);

    /// <summary>Release the entire package for production.</summary>
    [HttpDelete("{packageName}/hold"), Authorize("productmanager:access"), Authorize("productmanager:manage")]
    public Task<IActionResult> Release(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.Release, token);

    /// <summary>Retire unprotected current candidates while retaining pending source evidence.</summary>
    [HttpPut("{packageName}/discard"), Authorize("productmanager:access"), Authorize("productmanager:manage")]
    public Task<IActionResult> Discard(string packageName, CancellationToken token) =>
        Apply(packageName, PackageAction.Discard, token);

    /// <summary>Return the queued job location, or 204 for a synchronous operation.</summary>
    private async Task<IActionResult> Apply(string packageName, PackageAction command, CancellationToken token, DeliveryNotice? notice = null, bool manual = false) {
        var actor = User.FindFirstValue(ClaimTypes.PrimarySid) ?? User.Identity?.Name ?? throw new UnauthorizedAccessException();
        var job = await packages.ExecuteAsync(packageName, command, actor, token, notice, manual);
        return job.HasValue ? Accepted($"/jobs/{job}", new { jobId = job }) : NoContent();
    }
}
