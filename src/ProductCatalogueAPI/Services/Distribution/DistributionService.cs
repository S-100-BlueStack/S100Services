using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Scheduling;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Coordinates provider handoffs, verified decisions and reconciliation for the exact eligible members.</summary>
public sealed class DistributionService(WorkflowDatabase database, JobService jobs, RegistrationService registration, IHostEnvironment environment)
{
    /// <summary>Reserve each current member not yet delivered. Reconciliation may resume only an unchanged, confirmed-absent transfer.</summary>
    internal async Task<Guid> PublishAsync(WorkflowTransaction tx, PackageSnapshot package, SendToIcEncMode mode) {
        Require(mode == SendToIcEncMode.Live || mode == SendToIcEncMode.Simulation && environment.IsDevelopment());
        Require(package.ConsistentCandidates && package.Products.All(x => x.Accepted || !x.Protected));
        var transfers = package.Products.Where(x => !x.Accepted).Select(x => new PublicationInput(Guid.NewGuid(), x.DatasetName, x.Spec,
            x.Current!.Edition, x.Current.Update, x.Current.CandidateId) { Mode = mode }).ToArray();
        var id = await jobs.EnqueueAsync(tx, package.Bathymetric ? PublishBathymetricSurface : PublishDataset, new(package.Identities, Publication: transfers, Mode: mode), package.PackageId);
        foreach (var transfer in transfers) await tx.Deliveries.Reserve(transfer, id, mode);
        return id;
    }

    /// <summary>Transport failure after preparation is uncertain even if the worker observed an exception.</summary>
    internal async Task RecordTransfersAsync(WorkflowTransaction tx, PackageSnapshot package, Job job, PublicationOutcome[] outcomes) {
        var assigned = job.Plan.Publication!;
        Require(job.Prepared && outcomes.Length == assigned.Length && outcomes.All(x => x != null) &&
            assigned.All(t => outcomes.Count(x => x.DeliveryId == t.DeliveryId) == 1));
        foreach (var transfer in assigned) {
            var sent = outcomes.Single(x => x.DeliveryId == transfer.DeliveryId).Delivered;
            var simulate = sent && transfer.Mode == SendToIcEncMode.Simulation;
            Require(await tx.Deliveries.RecordTransfer(job.JobId, transfer, sent, simulate) == 1);
            if (simulate) await tx.Packages.SetStatus(transfer.CandidateId, LifecycleStatus.AcceptedForDistribution);
        }
        var current = await tx.Packages.Load(package.PackageId);
        if (current.Accepted) await registration.EnqueueAsync(tx, current);
    }

    private static bool IsValidReference(string? text) => text is { Length: > 0 and <= 128 } &&
        !text.StartsWith("SIMULATION-", StringComparison.OrdinalIgnoreCase) && text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or '#' or '/');

    /// <summary>An empty acknowledgement closes the entire rejected package only after all transfers are resolved.</summary>
    internal async Task<Guid?> AcknowledgeAsync(WorkflowTransaction tx, PackageSnapshot package, DeliveryNotice? notice, string actor) {
        if (notice is null) {
            Require(package.CanCloseRejection);
            await tx.Packages.Record(package.PackageId, "RejectionAcknowledged", actor);
            foreach (var x in package.Products)
                await tx.Packages.Retire(x, x.Transfer?.Decision == DeliveryDecision.Rejected
                    ? CandidateOutcome.Rejected : CandidateOutcome.PackageRejected);
            if (!package.Bathymetric) {
                // Skipped edits were never consumed by a scan. The admission cutoff remains unchanged.
                await tx.Observations.CloseEncRejection(package.PackageId);
            }
            return null;
        }
        var product = package.Products.SingleOrDefault(x => x.Transfer?.DeliveryId == notice.DeliveryId) ?? throw new WorkflowConflict();
        var candidate = product.Current!;
        Require(product.Transfer is { State: DeliveryState.Delivered, Decision: null, Mode: "Live" } &&
            candidate.Edition == notice.Edition && candidate.Update == notice.Update && IsValidReference(notice.NoticeReference) &&
            Enum.IsDefined(notice.Decision) && notice.Reason?.Length is not > 500);
        Require(await tx.Deliveries.RecordNotice(notice) == 1);
        await tx.Packages.SetStatus(candidate.CandidateId, notice.Decision == DeliveryDecision.Accepted ? LifecycleStatus.AcceptedForDistribution : LifecycleStatus.Rejected);
        var current = await tx.Packages.Load(package.PackageId);
        return current.Accepted ? await registration.EnqueueAsync(tx, current) : null;
    }

    internal Task<bool> ReconcileAsync(Guid jobId, Guid deliveryId, TransferResolution resolution, string actor, CancellationToken token) =>
        database.Write(token, async tx => {
            var attempt = await tx.Jobs.JobById(jobId);
            Require(attempt.IsPublication && attempt.FinishedAtUtc.HasValue && resolution.WorkerStopped && resolution.Received.HasValue && IsValidReference(resolution.EvidenceReference));
            var transfer = attempt.Plan.Publication!.SingleOrDefault(t => t.DeliveryId == deliveryId) ?? throw new WorkflowConflict();
            var received = resolution.Received == true;
            Require(!received || transfer.Mode == SendToIcEncMode.Live);
            var state = received ? DeliveryState.Delivered : DeliveryState.Absent;
            if (await tx.Deliveries.FindResolution(jobId, deliveryId, state, resolution.EvidenceReference) != null) return true;
            Require(await tx.Deliveries.Resolve(jobId, deliveryId, transfer.CandidateId, state, resolution.EvidenceReference, received) == 1);
            if (!received) await tx.Packages.SetStatus(transfer.CandidateId, LifecycleStatus.ReadyForDistribution);
            await tx.Packages.Record(attempt.PackageId!.Value, "TransferReconciled", actor);
            return true;
        });
}
