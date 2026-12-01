using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.Operations;
using ProductCatalogueAPI.Services.Locking;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Starts exact API-owned export and candidate discard workflows.</summary>
[Authorize("productmanager:manage")]
[ApiController]
[Route("export")]
public sealed partial class ExportController(IS128Catalogue products, IEncPackageRepository packages, ScheduledEncWorkflow exports, ScheduledDiscard discard,
    IProductWorkflowRepository workflows, IDatasetLockService locks, TimeProvider clock) : ControllerBase
{
    /// <summary>Reserves source snapshot construction for both currently mapped ENC members.</summary>
    /// <param name="packageName">Canonical S-101 dataset name for the mapped pair.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <param name="idempotencyKey">Optional durable request GUID. Retry the same source event with the same key.</param>
    /// <returns>HTTP 202 with the snapshot job, or HTTP 409 when a new request cannot be reserved.</returns>
    [HttpPost("{packageName}/newexport")]
    public async Task<IActionResult> NewExport(string packageName, CancellationToken token, [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null) {
        if (!ScheduledEncWorkflow.ValidName(packageName))
            return BadRequest("Provide the S-101 package name.");
        if (idempotencyKey == Guid.Empty)
            return BadRequest("Idempotency-Key must be a non-empty GUID.");
        var product = ExportProductResolver.Resolve(products, packageName);
        if (product is null)
            return NotFound();
        if (product.ProductSpecification != ProductSpecification.S101)
            return BadRequest("Provide the S-101 package name.");
        var job = await exports.QueueManualAsync(product.DatasetName, token, idempotencyKey);
        return job is Guid id
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id })
            : Conflict("The package or its mapped member is unavailable.");
    }

    /// <summary>Queues a discard of the exact current candidate or its owning pair.</summary>
    [HttpPost("{name}/discard")]
    public async Task<IActionResult> Discard(string name, CancellationToken token) {
        var product = ExportProductResolver.Resolve(products, name);
        if (product is null)
            return NotFound();
        var actor = User.Identity?.Name ?? "Authenticated operator";
        var package = await packages.GetCurrentForDatasetAsync(product.DatasetName, token);
        var job = package is null ? await discard.QueueMemberAsync(product.DatasetName, product.ProductSpecification, actor, token)
            : await discard.QueuePackageAsync(package.Id, actor, token);
        return job is Guid id ? Accepted($"jobs/{id:D}", new { jobId = id }) : Conflict("There is no eligible candidate.");
    }

    /// <summary>Returns the durable status of the exact snapshot, compiler or discard operation.</summary>
    [HttpGet("operations/{id:guid}")]
    public async Task<ActionResult<ScheduledJobStatus>> Operation(Guid id, [FromServices] ScheduledJobRepository jobs, CancellationToken token) =>
        await jobs.GetAsync(id, token) is { JobType: ScheduledJobType.BuildEncSnapshot or ScheduledJobType.ExportEncMember or ScheduledJobType.DiscardCandidate } job
            ? Ok(job) : NotFound();

    /// <summary>Blocks new export work and publication while preserving the current candidate.</summary>
    [HttpPut("{name}/hold")]
    public Task<IActionResult> Hold(string name, CancellationToken token) => SetHoldAsync(name, true, token);

    /// <summary>Releases a manual hold so the persisted source replay can resume.</summary>
    [HttpDelete("{name}/hold")]
    public Task<IActionResult> Release(string name, CancellationToken token) => SetHoldAsync(name, false, token);

    private async Task<IActionResult> SetHoldAsync(string name, bool enabled, CancellationToken token) {
        var catalogue = products;
        var product = ExportProductResolver.Resolve(catalogue, name);
        if (product is null)
            return NotFound();
        await using var gate = await locks.TryAcquireAsync(ProductTrackLockKey.For(product.DatasetName, product.ProductSpecification), token);
        if (gate is null)
            return Conflict("The selected product is busy.");
        var track = await workflows.GetTrackAsync(product.DatasetName, product.ProductSpecification, token);
        if (!enabled) {
            if (track is { IsManuallyFrozen: true } &&
                !await workflows.ClearManualFreezeAsync(track.Id, User.Identity?.Name, clock.GetUtcNow().UtcDateTime, token))
                return Conflict("The previous execution lease must expire before this hold can be released.");
            return NoContent();
        }
        if (track is null) {
            var version = await catalogue.ReadElectronicProductVersionAsync(product.DatasetName, product.ProductSpecification.ToString(), token);
            if (version?.Edition is not int edition || version.Update is not int update)
                return Conflict("No current published version is available.");
            var engine = product.ProductSpecification == ProductSpecification.S102 ? ExportEngineKind.Hdf5 : ExportEngineKind.IsoIec8211;
            track = await workflows.GetOrCreateTrackAsync(product.DatasetName, product.ProductSpecification, engine, edition, update, token);
        }
        if (track.IsManuallyFrozen)
            return NoContent();
        if (track.State == ProductState.InTransit || !await workflows.SetManualFreezeAsync(track.Id, User.Identity?.Name, clock.GetUtcNow().UtcDateTime, token))
            return Conflict("The product state prevents a hold.");
        return NoContent();
    }
}
