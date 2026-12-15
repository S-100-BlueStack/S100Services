using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Production;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Retry authoritative registration of the exact accepted members.</summary>
[Route("catalogue"), Authorize("productmanager:access"), Authorize("productmanager:manage")]
public sealed class CatalogueController(PackageWorkflow workflow) : PackageOperationController(workflow)
{
    /// <summary>Retry authoritative registration of the exact accepted members. Requires the observed X-Action-Snapshot.</summary>
    [HttpPost("{packageName}"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> CatalogueDataset(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.CatalogueDataset, snapshot, token);
}