using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Exposes accepted ENC publication evidence and applies the SQL half of finalization.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/catalogue-maintenance")]
public sealed class CatalogueMaintenanceController(ScheduledJobRepository jobs, IOptions<ScheduledJobOptions> options,
    AcceptedEncPublicationWorkflow finalization, ScheduledPublication publication) : ControllerBase
{
    private string Sid => User.FindFirstValue(ClaimTypes.PrimarySid)!;

    /// <summary>Lists accepted pairs still waiting for the external S-128 writer under the reconciliation lease.</summary>
    [HttpPost("pending")]
    public async Task<ActionResult<Guid[]>> Pending(Guid id, JobLease lease, CancellationToken token) {
        if (!options.Value.MaintenanceExecutionEnabled)
            return Conflict();
        var pending = await finalization.ReadPendingAsync(id, lease, Sid, token);
        return pending is null ? Conflict() : Ok(pending);
    }

    /// <summary>Supplies the candidate versions and exact S-101 artifacts for one accepted pair.</summary>
    [HttpPost("{packageId:guid}/prepare")]
    public async Task<ActionResult<AcceptedEncPublication>> Prepare(Guid id, Guid packageId, JobLease lease, CancellationToken token) {
        if (!options.Value.MaintenanceExecutionEnabled)
            return Conflict();
        var plan = await finalization.PrepareAsync(id, packageId, lease, Sid, token);
        return plan is null ? Conflict() : Ok(plan);
    }

    /// <summary>Finalizes SQL only after the external write is visible in both exact S-128 surface rows.</summary>
    [HttpPost("{packageId:guid}/complete")]
    public async Task<ActionResult<JobReceipt>> Complete(Guid id, Guid packageId, JobLease lease, CancellationToken token) {
        if (!options.Value.MaintenanceExecutionEnabled)
            return Conflict();
        var result = await finalization.CompleteAsync(id, packageId, lease, Sid, token);
        return result is null ? Conflict() : Ok(result);
    }

    /// <summary>Completes reconciliation dispatch or applies configured automatic publication admission.</summary>
    [HttpPost]
    public async Task<ActionResult<JobReceipt>> Execute(Guid id, JobLease lease, CancellationToken token) {
        var job = await jobs.GetAsync(id, token);
        if (job?.JobType == ScheduledJobType.SchedulePublication)
            return options.Value.AutomaticSimulationPublicationEnabled &&
                await publication.ScheduleSimulationAsync(id, lease, Sid, token) is { } admission ? Ok(admission) : Conflict();
        if (!options.Value.MaintenanceExecutionEnabled || job?.JobType != ScheduledJobType.ReconcileAcceptedPackages)
            return Conflict();
        var receipt = await jobs.CompleteMaintenanceAsync(id, lease, Sid, token);
        return receipt is null ? Conflict() : Ok(receipt);
    }

}
