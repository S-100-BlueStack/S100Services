using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Production;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Retry interrupted S-101 validation on the original exchange set.</summary>
[Route("validation"), Authorize("productmanager:access"), Authorize("productmanager:manage")]
public sealed class ValidationController(PackageWorkflow workflow) : PackageOperationController(workflow)
{
    /// <summary>Retry interrupted S-101 validation on the original exchange set. Requires the observed X-Action-Snapshot.</summary>
    [HttpPost("{packageName}"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> Validate(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.Validate, snapshot, token);
}