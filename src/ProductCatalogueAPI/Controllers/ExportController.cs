using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Production;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Start production for observed changes or a required member repair.</summary>
[Route("export"), Authorize("productmanager:manage")]
public sealed class ExportController(PackageWorkflow workflow) : PackageOperationController(workflow)
{
    /// <summary>Start production for observed changes or a required member repair. Requires the observed X-Action-Snapshot.</summary>
    [HttpPost("{packageName}"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> Export(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.Export, snapshot, token);

    /// <summary>Development only. Create real test candidates without a detector observation.</summary>
    [HttpPost("{packageName}/dry-run")]
    public Task<IActionResult> DryRun(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.Export, snapshot, token, manual: true);
}