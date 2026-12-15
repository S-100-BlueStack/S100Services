using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Production;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Reserve delivery only for ready members that still require transfer.</summary>
[Route("publication"), Authorize("productmanager:distribute")]
public sealed class PublicationController(PackageWorkflow workflow) : PackageOperationController(workflow)
{
    /// <summary>Reserve delivery only for ready members that still require transfer. Requires the observed X-Action-Snapshot.</summary>
    [HttpPost("{packageName}"), ProducesResponseType(202), ProducesResponseType(409)]
    public Task<IActionResult> Publish(string packageName, [FromHeader(Name = Header)] string snapshot, CancellationToken token) =>
        Apply(packageName, PackageAction.Publish, snapshot, token);

    /// <summary>Submit an independently verified live decision, or omit the body to acknowledge rejected members for repair.</summary>
    [HttpPut("{packageName}/acknowledge")]
    public Task<IActionResult> Acknowledge(string packageName, [FromHeader(Name = Header)] string snapshot,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeliveryNotice? notice, CancellationToken token) =>
        Apply(packageName, PackageAction.Acknowledge, snapshot, token, notice);
}