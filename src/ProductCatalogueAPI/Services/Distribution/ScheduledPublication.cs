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
    EncCatalogueVersionFence versions, TimeProvider clock)
{
    /// <summary>Persists the selected mode and candidate identities before assigning a lease.</summary>
    internal Task<Guid> QueuePairAsync(string name, Guid packageId, EncPackageSendMember[] members, CancellationToken token, SendToIcEncMode mode = SendToIcEncMode.Live) =>
        jobs.EnqueueWorkflowAsync(ScheduledJobType.PublishDataset, packageId.ToString("D"),
            new PublicationWork(name, ProductSpecification.S101, mode, packageId, members), token, packageId);

    internal Task<PublicationInput[]?> PrepareAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<PublicationInput[]>(id, lease, sid, ScheduledJobType.PublishDataset, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            if (work is null || !ModeMatches(work))
                return null;
            return await ReservePairAsync(db, tx, work, id, token);
        }, token);

    /// <summary>Revalidates the live publication observation after bytes have been staged locally.</summary>
    internal async Task<bool> IsTransferCurrentAsync(Guid id, JobLease lease, string sid, CancellationToken token, bool refreshCatalogue = false) {
        var work = await jobs.ReadWorkflowAsync<PublicationWork>(id, lease, sid, ScheduledJobType.PublishDataset, token);
        return work is not null && ModeMatches(work) &&
            await IsCurrentAsync(work, token, refreshCatalogue);
    }

    /// <summary>Records all reserved outcomes together, including uncertain or interrupted transfers.</summary>
    internal Task<JobReceipt?> SubmitAsync(Guid id, string sid, JobLease lease, PublicationOutcome[] outcomes, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, ScheduledJobType.PublishDataset, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            if (work is null || work.Mode is not (SendToIcEncMode.Live or SendToIcEncMode.Simulation) ||
                (work.Mode == SendToIcEncMode.Simulation && !ModeMatches(work)))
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

    private async Task<PublicationInput[]?> ReservePairAsync(SqlConnection db, SqlTransaction tx, PublicationWork work,
        Guid jobId, CancellationToken token) {
        var packageId = work.PackageId;
        var members = work.Members;
        var s101 = members.SingleOrDefault(m => m.Specification == ProductSpecification.S101);
        var s57 = members.SingleOrDefault(m => m.Specification == ProductSpecification.S57);
        if (s101 is null || members.Length != (s57 is null ? 1 : 2))
            return null;
        var active = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.EncPackage p WITH (UPDLOCK, HOLDLOCK)
            WHERE p.package_id = @PackageId AND p.source_dataset_name = @S101 AND (p.s57_dataset_name = @S57 OR p.s57_dataset_name IS NULL AND @S57 IS NULL)
              AND p.s101_discarded = 0 AND p.s57_discarded = 0 AND NULLIF(LTRIM(RTRIM(p.error_message)), '') IS NULL;
            """, new { PackageId = packageId, S101 = s101.DatasetName, S57 = s57?.DatasetName }, tx, cancellationToken: token));
        if (active != 1)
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
            var settledMode = await db.QuerySingleOrDefaultAsync<int?>(new CommandDefinition("""
                SELECT COALESCE(TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')), 2)
                    FROM dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK)
                    JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) ON t.product_export_track_id = d.product_export_track_id
                    JOIN dbo.Product p ON p.product_id = t.product_id
                    JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id
                    JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id
                    WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification
                      AND d.product_revision_id = @RevisionId
                      AND (d.status = 'Accepted' AND t.state = @Accepted OR d.status = 'Delivered' AND t.state = @InTransit)
                      AND t.candidate_edition = r.edition_number AND t.candidate_update = r.update_number AND
                      r.product_revision_id = (SELECT TOP (1) newer.product_revision_id FROM dbo.ProductRevision newer
                          WHERE newer.product_export_track_id = t.product_export_track_id ORDER BY created_at_utc DESC, product_revision_id DESC)
                """, new { member.DatasetName, Specification = member.Specification.ToString(), member.RevisionId,
                    Accepted = ProductState.AcceptedForDistribution, InTransit = ProductState.InTransit }, tx, cancellationToken: token));
            if (settledMode.HasValue) {
                // Never combine a real delivery with a simulated acceptance in the same package.
                if (settledMode.Value != (int)work.Mode)
                    return null;
                continue;
            }
            var delivery = await IcEncDeliveryRepository.ReserveScheduledAsync(db, tx, member.DatasetName, member.Specification, member.Edition,
                member.Update, jobKey, clock.GetUtcNow().UtcDateTime, token, packageId, member.RevisionId, work.Mode);
            if (delivery is null)
                return null;
            deliveries.Add(delivery);
        }
        return deliveries.Count > 0 ? deliveries.ToArray() : null;
    }

    private bool ModeMatches(PublicationWork work) =>
        (work.Mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation) && enc.CurrentValue.Mode == work.Mode;

    private async Task<bool> IsCurrentAsync(PublicationWork work, CancellationToken token, bool refreshCatalogue = false) {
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

    internal sealed record PublicationWork(string DatasetName, ProductSpecification Specification, SendToIcEncMode Mode, Guid PackageId, EncPackageSendMember[] Members);
}
