using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Exposes the one-time transfer handoff and worker-owned publication receipts.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/publication")]
public sealed class PublicationExecutionController(ScheduledPublication publication, ScheduledJobRepository jobs) : ControllerBase
{
    /// <summary>Reserves one exact delivery and returns its immutable identity to the current lease owner.</summary>
    [HttpPost("prepare")]
    public async Task<ActionResult<PublicationDispatch>> Prepare(Guid id, JobLease lease, CancellationToken token) =>
        await publication.PrepareAsync(id, lease, Sid, token) is { } dispatch ? Ok(dispatch) : Conflict();

    /// <summary>Streams the exact prepared payload and its stored SHA-256 digest.</summary>
    [HttpPost("input")]
    public async Task<IActionResult> Input(Guid id, PublicationDownload request, CancellationToken token) {
        var found = await jobs.StreamPublicationAsync(id, request.Lease, Sid, request.DeliveryId, async (stream, hash, size, ct) => {
            Response.ContentType = "application/zip";
            Response.ContentLength = size;
            Response.Headers["X-Content-SHA256"] = hash;
            await stream.CopyToAsync(Response.Body, ct);
        }, token);
        return found ? new EmptyResult() : Conflict();
    }

    /// <summary>Applies deterministic generated-response delivery without using the provider.</summary>
    [HttpPost("simulate")]
    public async Task<ActionResult<JobReceipt>> Simulate(Guid id, JobLease lease, CancellationToken token) =>
        await publication.SimulateAsync(id, lease, Sid, token) is { } receipt ? Ok(receipt) : Conflict();

    /// <summary>Commits receipt or uncertainty under the original execution lease.</summary>
    [HttpPost("result")]
    public async Task<ActionResult<JobReceipt>> Result(Guid id, PublicationResult result, CancellationToken token) =>
        await publication.SubmitAsync(id, Sid, result, token) is { } receipt ? Ok(receipt) : Conflict();

    /// <summary>Completes the paired operation once all exact transfer receipts have been recorded.</summary>
    [HttpPost("finish-pair")]
    public async Task<ActionResult<JobReceipt>> FinishPair(Guid id, JobLease lease, CancellationToken token) =>
        await publication.FinishPairAsync(id, lease, Sid, token) is { } receipt ? Ok(receipt) : Conflict();

    private string Sid => User.FindFirstValue(ClaimTypes.PrimarySid)!;
}
