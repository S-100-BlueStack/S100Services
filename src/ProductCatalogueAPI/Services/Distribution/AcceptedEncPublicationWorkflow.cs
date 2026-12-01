using System.Text.Json;
using Dapper;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Completes accepted ENC workflow state after verifying the Scheduler's S-128 write.</summary>
public sealed class AcceptedEncPublicationWorkflow(ScheduledJobRepository jobs, IEncPackageAcknowledgementRepository acknowledgements,
    IS128Catalogue catalogue, TimeProvider clock)
{
    /// <summary>Returns the accepted pair IDs visible under the current reconciliation lease.</summary>
    internal Task<Guid[]?> ReadPendingAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<Guid[]>(id, lease, sid, ScheduledJobType.ReconcileAcceptedPackages, async (_, _, _) =>
            (await acknowledgements.GetPendingAsync(token)).Select(p => p.Id).ToArray(), token);

    /// <summary>Loads the immutable S-128 publication input under the current reconciliation lease.</summary>
    internal Task<AcceptedEncPublication?> PrepareAsync(Guid id, Guid packageId, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<AcceptedEncPublication>(id, lease, sid, ScheduledJobType.ReconcileAcceptedPackages,
            (_, _, _) => acknowledgements.GetPublicationAsync(packageId, token), token);

    /// <summary>Checks both published members and commits the SQL finalization under the reconciliation lease.</summary>
    internal Task<JobReceipt?> CompleteAsync(Guid id, Guid packageId, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<JobReceipt>(id, lease, sid, ScheduledJobType.ReconcileAcceptedPackages, async (db, tx, payload) => {
            var completed = payload is null ? [] : JsonSerializer.Deserialize<HashSet<Guid>>(payload) ?? [];
            if (completed.Contains(packageId))
                return new JobReceipt(ScheduledJobState.Succeeded);
            var plan = await acknowledgements.GetPublicationAsync(packageId, token);
            if (plan is null)
                return null;
            var versions = await catalogue.ReadPublicationVersionsAsync(plan.S101DatasetName, plan.S57DatasetName, token);
            if (versions.S101 is not { } s101 || versions.S57 is not { } s57 ||
                s101.Edition != plan.S101Edition || s101.Update != plan.S101Update ||
                s57.Edition != plan.S57Edition || s57.Update != plan.S57Update)
                return null;
            await EncPackageAcknowledgementRepository.CompleteAsync(db, tx, plan, clock.GetUtcNow().UtcDateTime, token);
            completed.Add(packageId);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ScheduledWorkflow SET payload = @Payload WHERE job_id = @Id;
                IF @@ROWCOUNT = 0
                    INSERT dbo.ScheduledWorkflow(job_id, job_type, work_key, payload)
                    VALUES (@Id, @Type, 'catalogue-finalization', @Payload);
                """, new { Id = id, Type = (int)ScheduledJobType.ReconcileAcceptedPackages, Payload = JsonSerializer.Serialize(completed) },
                tx, cancellationToken: token));
            return new JobReceipt(ScheduledJobState.Succeeded);
        }, token);
}
