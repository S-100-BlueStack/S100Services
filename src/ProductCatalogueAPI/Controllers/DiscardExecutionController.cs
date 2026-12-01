using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Operations;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Applies an exact SQL discard when dispatched by Scheduler.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/discard")]
public sealed class DiscardExecutionController(ScheduledDiscard discard) : ControllerBase
{
    /// <summary>Applies the discard and commits its successful receipt together.</summary>
    [HttpPost]
    public async Task<ActionResult<JobReceipt>> Execute(Guid id, JobLease lease, CancellationToken token) =>
        await discard.ExecuteAsync(id, lease, User.FindFirstValue(ClaimTypes.PrimarySid)!, token) is { } receipt ? Ok(receipt) : Conflict();
}
