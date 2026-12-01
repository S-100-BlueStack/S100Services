using ProductCatalogueAPI.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Records;
using ProductCatalogueAPI.Services.Operations;

namespace ProductCatalogueAPI.Controllers;

public sealed partial class PublicationController
{
    /// <summary>Queues current ready members for simulated delivery and generated response processing.</summary>
    /// <param name="sourceName">S-101 package identity.</param>
    /// <param name="request">Exact active package expected by the caller.</param>
    /// <param name="cancellationToken">Cancels eligibility reads before enqueueing.</param>
    /// <returns>A durable job identifier, or an eligibility conflict.</returns>
    [Authorize("productmanager:distribute")]
    [HttpPost("packages/{sourceName}/send")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Send(string sourceName, [FromBody] EncPackageSendRequest request, [FromServices] IEncPackageActionService actions, CancellationToken cancellationToken) {
        if (!actions.Enabled) return StatusCode(503, new { code = "PACKAGE_ACTIONS_DISABLED", message = "ENC package actions are disabled." });
        if (request is null || request.PackageId == Guid.Empty) return BadRequest(new { code = "PACKAGE_ACTION_INVALID", message = "A current package is required." });
        var jobId = await actions.QueueSendAsync(sourceName, request.PackageId, cancellationToken);
        return jobId is null ? Conflict(new { code = "PACKAGE_SEND_UNAVAILABLE", message = "Both exports must be Ready without errors, the package must be resumed, and both simulation modes must be enabled." }) : Accepted($"jobs/{jobId}", new { jobId, packageId = request.PackageId });
    }

}
