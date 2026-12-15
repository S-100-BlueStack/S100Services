using Microsoft.Data.SqlClient;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Scheduling;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Queues exact delivery intent and fences the non-repeatable provider handoff.</summary>
public sealed class ScheduledPublication(ScheduledJobRepository jobs, IOptionsMonitor<SendToIcEncOptions> enc,
    EncCatalogueVersionFence versions, TimeProvider clock, IS128Catalogue catalogue)
{
    internal Task<bool> CanPublishAsync(EncPackage package, ProductExportTrackRecord? primary, ProductExportTrackRecord? mapped, CancellationToken token) =>
        versions.CanPublishAsync(package, primary, mapped, token);

    /// <summary>Persists the selected mode and candidate identities before assigning a lease.</summary>
    internal Task<Guid?> QueuePairAsync(string name, Guid packageId, EncPackageSendMember[] members, CancellationToken token, SendToIcEncMode mode = SendToIcEncMode.Live, string? snapshot = null) =>
        mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation ? jobs.QueuePublicationAsync(new PublicationWork(name, ProductSpecification.S101, mode, packageId, members), token, snapshot) : Task.FromResult<Guid?>(null);

    /// <summary>Queues a single independent bathymetric candidate on the common publication slot.</summary>
    internal Task<Guid?> QueueBathymetricAsync(EncPackageSendMember member, int publishedEdition, SendToIcEncMode mode, CancellationToken token) =>
        mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation ? jobs.QueuePublicationAsync(new PublicationWork(member.DatasetName, ProductSpecification.S102, mode, null, [member], publishedEdition), token) : Task.FromResult<Guid?>(null);

    internal Task<PublicationInput[]?> PrepareAsync(Guid id, JobLease lease, string sid, CancellationToken token, ScheduledJobType type = ScheduledJobType.PublishDataset) =>
        jobs.UseWorkflowAsync<PublicationInput[]>(id, lease, sid, type, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            if (work is null || !ModeMatches(work))
                return null;
            return await ReserveAsync(db, tx, work, id, token);
        }, token);

    /// <summary>Revalidates the live publication observation after bytes have been staged locally.</summary>
    internal async Task<bool> IsTransferCurrentAsync(Guid id, JobLease lease, string sid, CancellationToken token, bool refreshCatalogue = false, ScheduledJobType type = ScheduledJobType.PublishDataset) {
        var work = await jobs.ReadWorkflowAsync<PublicationWork>(id, lease, sid, type, token);
        return work is not null && ModeMatches(work) &&
            await IsCurrentAsync(work, token, refreshCatalogue);
    }

    /// <summary>Records all reserved outcomes together, including uncertain or interrupted transfers.</summary>
    internal Task<JobReceipt?> SubmitAsync(Guid id, string sid, JobLease lease, PublicationOutcome[] outcomes, CancellationToken token, ScheduledJobType type = ScheduledJobType.PublishDataset) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, type, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            if (work is null || work.Mode is not (SendToIcEncMode.Live or SendToIcEncMode.Simulation))
                return false;
            var pending = (await db.QueryAsync<Guid>(new CommandDefinition("""
                SELECT delivery_id FROM dbo.ProductDelivery WITH (UPDLOCK)
                WHERE job_id = @Job AND status = 'Sending';
                """, new { Job = id }, tx, cancellationToken: token))).ToHashSet();
            if (outcomes.Length == 0 || !pending.SetEquals(outcomes.Select(outcome => outcome.DeliveryId)) || pending.Count != outcomes.Length)
                return false;

            foreach (var outcome in outcomes) {
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.ProductDelivery
                    SET status = @Status, completed_at_utc = SYSUTCDATETIME(), error_message = @Error
                    WHERE delivery_id = @DeliveryId AND job_id = @Job AND status = 'Sending';
                    IF @Status = 'Uncertain'
                        INSERT dbo.ProductStateHistory (product_state_history_id, product_export_track_id, state,
                            edition_number, update_number, owner, occurred_at_utc, error_code, error_message)
                        SELECT NEWID(), t.product_export_track_id, t.state, t.candidate_edition,
                            t.candidate_update, 'Distributor handoff', SYSUTCDATETIME(), 'IC_ENC_DELIVERY_UNCERTAIN', @Error
                        FROM dbo.ProductDelivery d JOIN dbo.ProductExportTrack t ON t.product_export_track_id = d.product_export_track_id
                        WHERE d.delivery_id = @DeliveryId;
                    """, new { outcome.DeliveryId, Job = id, Status = outcome.Delivered ? "Delivered" : "Uncertain",
                        Error = outcome.Delivered ? null : work.Mode == SendToIcEncMode.Simulation
                            ? "Reset the interrupted simulation after the worker has stopped."
                            : "Verify the provider intake before permitting a new submission." }, tx, cancellationToken: token));
            }
            if (work.Mode == SendToIcEncMode.Simulation) {
                // The receipt and synthetic decisions commit together. A lost HTTP response replays the receipt, not the decisions.
                var delivered = await db.QueryAsync<PublicationInput>(new CommandDefinition("""
                    SELECT d.delivery_id AS DeliveryId, p.dataset_name AS DatasetName, t.product_specification AS Specification,
                           r.edition_number AS Edition, r.update_number AS [Update], r.product_revision_id AS RevisionId
                    FROM dbo.ProductDelivery d
                    JOIN dbo.ProductExportTrack t ON t.product_export_track_id = d.product_export_track_id
                    JOIN dbo.Product p ON p.product_id = t.product_id
                    JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id
                    WHERE d.job_id = @Job AND d.status = 'Delivered';
                    """, new { Job = id }, tx, cancellationToken: token));
                foreach (var delivery in delivered) {
                    var notice = new IcEncAcknowledgement(delivery.DatasetName, Enum.Parse<ProductSpecification>(delivery.Specification),
                        delivery.Edition, delivery.Update, IcEncDecision.Accepted, $"SIMULATION-{delivery.DeliveryId:N}",
                        IcEncAcknowledgementSource.Simulation, DeliveryId: delivery.DeliveryId);
                    if (await EncPackageAcknowledgementRepository.RecordInTransactionAsync(db, tx, jobs, notice, clock.GetUtcNow().UtcDateTime, token) is null)
                        return false;
                }
            }
            return true;
        }, token, ScheduledJobRepository.HashWorkflowResult(outcomes));

    private async Task<PublicationInput[]?> ReserveAsync(SqlConnection db, SqlTransaction tx, PublicationWork work,
        Guid jobId, CancellationToken token) {
        var packageId = work.PackageId;
        var members = work.Members;
        if (work.Specification == ProductSpecification.S102) {
            if (packageId is not null || members is not [{ Specification: ProductSpecification.S102 } member] ||
                !await IsCurrentAsync(work, token, refreshCatalogue: true))
                return null;
            var reserved = await IcEncDeliveryRepository.ReserveScheduledAsync(db, tx, member.DatasetName, member.Specification,
                member.Edition, member.Update, jobId, clock.GetUtcNow().UtcDateTime, token, revisionId: member.RevisionId, mode: work.Mode);
            return reserved is null ? null : [reserved];
        }
        if (work.Specification != ProductSpecification.S101 || packageId is null)
            return null;
        var package = await db.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition(EncPackageRepository.SelectHeaderSql +
            " WITH (UPDLOCK, HOLDLOCK) WHERE package_id = @PackageId AND source_dataset_name = @Name;",
            new { PackageId = packageId, Name = work.DatasetName }, tx, cancellationToken: token));
        if (package is null)
            return null;
        // Ignore only this lease's own publication job; all other unfinished work still blocks admission.
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, ScheduledJobRepository.PackageNames(package), token, jobId);
        if (!ScheduledJobRepository.MatchesPublicationMembers(package, tracks, work))
            return null;
        var jobKey = jobId;
        // Prepare is one-time even when the response was lost. The operator owns uncertain provider recovery.
        if (await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.ProductDelivery WITH (UPDLOCK, HOLDLOCK) WHERE job_id = @Job;
            """, new { Job = jobKey }, tx, cancellationToken: token)) != 0)
            return null;
        // Do not create one-time provider reservations from a stale observation. The final handoff
        // verifies again after the bytes are staged, because the authoritative catalogue may have changed.
        if (!await IsCurrentAsync(work, token, refreshCatalogue: true))
            return null;

        var deliveries = new List<PublicationInput>(2);
        foreach (var member in members.OrderBy(m => m.Specification)) {
            // ReserveScheduledAsync requires ReadyForDistribution and the exact latest revision.
            // Returning null rolls back the entire lease transaction, including earlier members.
            var delivery = await IcEncDeliveryRepository.ReserveScheduledAsync(db, tx, member.DatasetName, member.Specification, member.Edition,
                member.Update, jobKey, clock.GetUtcNow().UtcDateTime, token, packageId, member.RevisionId, work.Mode);
            if (delivery is null)
                return null;
            deliveries.Add(delivery);
        }
        return deliveries.Count == members.Length ? deliveries.ToArray() : null;
    }

    private bool ModeMatches(PublicationWork work) =>
        (work.Mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation) &&
        (work.Specification == ProductSpecification.S102 ? enc.Get(SendToIcEncOptions.BathymetricSectionName) : enc.CurrentValue).Mode == work.Mode;

    private async Task<bool> IsCurrentAsync(PublicationWork work, CancellationToken token, bool refreshCatalogue = false) {
        if (work.Specification == ProductSpecification.S102) {
            if (!catalogue.IsAvailable || work.Members is not [{ Specification: ProductSpecification.S102 } surface] ||
                work.PublishedEdition is not int expected)
                return false;
            var version = refreshCatalogue
                ? await catalogue.ReadFreshElectronicProductVersionAsync(surface.DatasetName, "S102", token)
                : await catalogue.ReadElectronicProductVersionAsync(surface.DatasetName, "S102", token);
            return version is not null && version.Edition == expected && version.Update == 0;
        }

        foreach (var member in work.Members) {
            var export = await jobs.FindEncExportAsync(member.RevisionId, token);
            if (export is not Guid exportId || await jobs.ReadEncPlanAsync(exportId, token) is not { } plan ||
                plan.PackageId != work.PackageId || !await versions.IsCurrentAsync(exportId, plan, token, refreshCatalogue))
                return false;
            // Each member fence checks both published versions, so one live observation is sufficient for the pair.
            refreshCatalogue = false;
        }
        return true;
    }

    internal sealed record PublicationWork(string DatasetName, ProductSpecification Specification, SendToIcEncMode Mode, Guid? PackageId, EncPackageSendMember[] Members, int? PublishedEdition = null);
}
