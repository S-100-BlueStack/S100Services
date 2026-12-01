using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Detection;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Provides source work and accepts exact evidence from the owner of the source execution lease.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/enc-source")]
public sealed class EncSourceExecutionController(ScheduledEncWorkflow workflow) : ControllerBase
{
    /// <summary>Returns the fixed source window and replay comparisons reserved for this claim.</summary>
    [HttpPost("scan-plan")]
    public async Task<ActionResult<EncScanPlan>> Plan(Guid id, JobLease lease, CancellationToken token) =>
        await workflow.PlanScanAsync(id, lease, Sid, token) is { } plan ? Ok(plan) : Conflict();

    /// <summary>Commits queue reservations and checkpoint together after a source scan.</summary>
    [HttpPost("scan-result")]
    [RequestSizeLimit(64 * 1024 * 1024)]
    public async Task<ActionResult<JobReceipt>> ScanResult(Guid id, EncScanResult result, CancellationToken token) =>
        await workflow.AcceptScanAsync(id, Sid, result, token) is { } receipt ? Ok(receipt) : Conflict();

    /// <summary>Returns the API-reserved edition and required features for the shared source snapshot.</summary>
    [HttpPost("snapshot-plan")]
    public async Task<ActionResult<EncSnapshotPlan>> Snapshot(Guid id, JobLease lease, CancellationToken token) =>
        await workflow.ReadSnapshotAsync(id, lease, Sid, token) is { } plan ? Ok(plan) : Conflict();

    /// <summary>Commits a verified snapshot and both compiler reservations under the current lease.</summary>
    [HttpPost("snapshot-result")]
    [RequestSizeLimit(256 * 1024 * 1024)]
    public async Task<ActionResult<JobReceipt>> SnapshotResult(Guid id, EncSnapshotResult result, CancellationToken token) =>
        await workflow.AcceptSnapshotAsync(id, Sid, result, token) is { } receipt ? Ok(receipt) : Conflict();

    private string Sid => User.FindFirstValue(ClaimTypes.PrimarySid)!;
}
