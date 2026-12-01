using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Accounts for a complete bathymetric archive scan under the current execution lease.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/bathymetric/result")]
public sealed class BathymetricExecutionController(ScheduledJobRepository jobs, BathymetricSurfaceService catalogue) : ControllerBase
{
    /// <summary>Durably reserves identified datasets and advances only the issued source cutoff.</summary>
    [HttpPost]
    public async Task<ActionResult<JobReceipt>> Result(Guid id, BathymetricScanResult result, CancellationToken token) {
        if (result.DatasetNames is null || result.DatasetNames.Length > 100)
            return BadRequest("A bathymetric scan supports at most 100 unique datasets.");
        var sid = User.FindFirstValue(ClaimTypes.PrimarySid)!;
        if (await jobs.GetAsync(id, token) is not { JobType: ScheduledJobType.DetectBathymetricChanges })
            return Conflict();
        var versions = new Dictionary<string, (string DatasetName, int PublishedEdition, int PublishedUpdate)>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in result.DatasetNames) {
            if (!BathymetricSurfaceService.IsDatasetName(name) ||
                await catalogue.ReadPublishedVersionAsync(name, token) is not { Edition: int edition, Update: int update } version ||
                !versions.TryAdd(version.DatasetName, (version.DatasetName, edition, update)))
                return Conflict("A dataset was absent, duplicated or renamed.");
        }
        var ordered = versions.Values.OrderBy(v => v.DatasetName, StringComparer.OrdinalIgnoreCase).ToArray();
        return await jobs.SubmitBathymetricScanAsync(id, sid, result, ordered, token) is { } receipt ? Ok(receipt) : Conflict();
    }
}
