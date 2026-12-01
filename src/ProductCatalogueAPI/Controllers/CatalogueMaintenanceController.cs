using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.History;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Runs authoritative API reconciliation when dispatched by a leased Scheduler operation.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/catalogue-maintenance")]
public sealed class CatalogueMaintenanceController(ScheduledJobRepository jobs, IOptions<ScheduledJobOptions> options,
    ProductHistoryReconciliation? history = null, IEncPackageFinalizationService? finalization = null) : ControllerBase
{
    /// <summary>Applies an idempotent reconciliation to evidence owned by the API.</summary>
    [HttpPost]
    public async Task<ActionResult<JobReceipt>> Execute(Guid id, JobLease lease, CancellationToken token) {
        if (!options.Value.MaintenanceExecutionEnabled || lease.InstanceId == Guid.Empty || lease.OperationId == Guid.Empty ||
            lease.LeaseId == Guid.Empty)
            return Conflict();

        var sid = User.FindFirstValue(ClaimTypes.PrimarySid)!;
        if (await jobs.CheckLeaseAsync(id, lease, sid, false, token) is not null) {
            var job = await jobs.GetAsync(id, token);
            // These are API workflows whose effects are authorized by existing durable
            // evidence and exact-domain locks. They never run provider work.
            switch (job?.JobType) {
                case ScheduledJobType.ReconcileProductHistory when history is not null:
                    await history.RunAsync(token);
                    break;
                case ScheduledJobType.ReconcileAcceptedPackages when finalization is not null:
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
