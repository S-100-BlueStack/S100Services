using ProductCatalogueAPI.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Records;
using ProductCatalogueAPI.Services.Operations;

namespace ProductCatalogueAPI.Controllers;

public sealed partial class ExportController
{
    /// <summary>Acknowledges a failed ENC package and retires both candidates to Idle without publishing either one.</summary>
    /// <param name="sourceName">S-101 source identity returned by GetActions.</param>
    /// <param name="request">Exact failed package expected by the operator.</param>
    /// <param name="cancellationToken">Cancels persistence before the paired transaction commits.</param>
    /// <returns>The stable acknowledgement cutoff, or a conflict if the package is no longer eligible.</returns>
    [Authorize("productmanager:manage")]
    [HttpPost("packages/{sourceName}/acknowledge")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Acknowledge(string sourceName, [FromBody] EncPackageAcknowledgeRequest request, [FromServices] IEncPackageActionService actions, CancellationToken cancellationToken) {
        if (!actions.Enabled) return StatusCode(503, new { code = "PACKAGE_ACTIONS_DISABLED", message = "ENC package actions are disabled." });
        if (request is null || request.PackageId == Guid.Empty || request.RejectedDeliveryIds is not { Length: >= 1 and <= 2 } ||
            request.RejectedDeliveryIds.Any(id => id == Guid.Empty) ||
            request.RejectedDeliveryIds.Distinct().Count() != request.RejectedDeliveryIds.Length || string.IsNullOrWhiteSpace(sourceName) || sourceName.Length > 64)
            return BadRequest(new { code = "PACKAGE_ACTION_INVALID", message = "An exact source, package and rejected deliveries are required." });
        var result = await actions.AcknowledgeFailureAsync(sourceName, request.PackageId, request.RejectedDeliveryIds, User.Identity?.Name ?? "Authenticated operator", cancellationToken);
        return result.Status == EncPackageFailureAcknowledgementStatus.Conflict
            ? Conflict(new { code = "PACKAGE_ACKNOWLEDGE_UNAVAILABLE", message = "The package changed, has no acknowledgeable failure, is held, is building or is completing successful publication. Refresh before retrying." })
            : Ok(new { packageId = request.PackageId, sourceDatasetName = sourceName.Trim().ToUpperInvariant(),
                acknowledgedAtUtc = result.AcknowledgedAtUtc, alreadyAcknowledged = result.Status == EncPackageFailureAcknowledgementStatus.AlreadyAcknowledged });
    }

    [Authorize("productmanager:manage")]
    [HttpPost("packages/{sourceName}/discard")]
    public async Task<IActionResult> Discard(string sourceName, [FromBody] EncPackageDiscardRequest request, [FromServices] IEncPackageActionService actions, CancellationToken cancellationToken) {
        if (!actions.Enabled) return StatusCode(503, new { code = "PACKAGE_ACTIONS_DISABLED", message = "ENC package actions are disabled." });
        if (request is null || request.PackageId == Guid.Empty)
            return BadRequest(new { code = "PACKAGE_ACTION_INVALID", message = "A current package is required." });
        var jobId = await actions.QueueDiscardAsync(sourceName, request.PackageId, cancellationToken);
        return jobId is null
            ? Conflict(new { code = "PACKAGE_ACTION_UNAVAILABLE", message = "This package cannot be discarded." })
            : Accepted($"jobs/{jobId}", new { jobId, packageId = request.PackageId });
    }

}
