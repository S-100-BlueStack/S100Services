using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Runs authoritative API reconciliation when dispatched by a leased Scheduler operation.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/catalogue-maintenance")]
public sealed class CatalogueMaintenanceController(ScheduledJobRepository jobs, IOptions<ScheduledJobOptions> options,
    IEncPackageFinalizationService finalization, ScheduledPublication publication) : ControllerBase
{
    /// <summary>Applies an idempotent reconciliation to evidence owned by the API.</summary>
    [HttpPost]
    public async Task<ActionResult<JobReceipt>> Execute(Guid id, JobLease lease, CancellationToken token) {
        if (lease.InstanceId == Guid.Empty || lease.OperationId == Guid.Empty ||
            lease.LeaseId == Guid.Empty)
            return Conflict();

        var sid = User.FindFirstValue(ClaimTypes.PrimarySid)!;
        var job = await jobs.GetAsync(id, token);
        if (job?.JobType == ScheduledJobType.SchedulePublication)
            return options.Value.AutomaticSimulationPublicationEnabled &&
                await publication.ScheduleSimulationAsync(id, lease, sid, token) is { } admission ? Ok(admission) : Conflict();
        if (!options.Value.MaintenanceExecutionEnabled)
            return Conflict();
        if (await jobs.CheckLeaseAsync(id, lease, sid, false, token) is not null) {
            // These are API workflows whose effects are authorized by existing durable
            // evidence and exact-domain locks. They never run provider work.
            switch (job?.JobType) {
                case ScheduledJobType.ReconcileAcceptedPackages:
                    await finalization.FinalizePendingAsync(token);
                    break;
                default:
                    return Conflict();
            }
        }

        var receipt = await jobs.CompleteMaintenanceAsync(id, lease, sid, token);
        return receipt is null ? Conflict() : Ok(receipt);
    }
}
