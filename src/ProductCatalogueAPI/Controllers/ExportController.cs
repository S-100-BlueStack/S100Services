using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Catalogue;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Starts exact API-owned export and candidate discard workflows.</summary>
/// <param name="products">Authoritative catalogue used to resolve the requested source.</param>
/// <param name="exports">API-owned export admission workflow.</param>
/// <param name="logger">Reports accepted export requests with their queue identifier.</param>
[Authorize("productmanager:manage")]
[ApiController]
[Route("export")]
public sealed class ExportController(IS128Catalogue products, ScheduledEncWorkflow exports, ILogger<ExportController> logger) : ControllerBase
{
    /// <summary>Reserves source snapshot construction for both currently mapped ENC members.</summary>
    /// <param name="datasetName">Canonical S-101 dataset name for the mapped pair.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <param name="productSpecification">Exact format, defaulting to S-101.</param>
    /// <param name="idempotencyKey">Optional durable request GUID. Retry the same source event with the same key.</param>
    /// <returns>HTTP 202 with the snapshot job, or HTTP 409 when a new request cannot be reserved.</returns>
    [HttpPost("{datasetName}")]
    public async Task<IActionResult> NewExport(string datasetName, CancellationToken token, [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null, [FromQuery] string? productSpecification = null) {
        if (!ScheduledEncWorkflow.ValidName(datasetName))
            return BadRequest("Provide the S-101 package name.");
        if (idempotencyKey == Guid.Empty)
            return BadRequest("Idempotency-Key must be a non-empty GUID.");
        var specification = productSpecification?.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant() ?? "S101";
        if (specification is not ("S101" or "S57"))
            return BadRequest("Export execution is available for S-101 and its mapped S-57 products.");

        var product = products.ElectronicProduct(datasetName, specification);
        if (product?.datasetName is not { } name)
            return NotFound();
        var source = specification == "S101" ? product :
            products.GetMappedElectronicProducts(name, "S101") is [var mapped] ? mapped : null;
        if (source?.datasetName is not { } sourceName)
            return Conflict("The selected S-57 product requires one exact S-101 source mapping.");
        var job = await exports.QueueManualAsync(sourceName.Trim(), token, idempotencyKey, specification == "S57" ? name.Trim() : null);
        if (job is not Guid id)
            return Conflict("The package or its mapped member is unavailable.");
        logger.LogInformation("API accepted export request. JobId: {JobId}. DatasetName: {DatasetName}. Specification: {Specification}.", id, sourceName.Trim(), specification);
        return AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id });
    }

}
