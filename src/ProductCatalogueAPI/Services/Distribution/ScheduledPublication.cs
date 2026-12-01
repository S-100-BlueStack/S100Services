using Microsoft.Data.SqlClient;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Services.ValidationEmail;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Queues exact delivery intent and fences the non-repeatable provider handoff.</summary>
public sealed class ScheduledPublication(ScheduledJobRepository jobs, IS128Catalogue products, IProductWorkflowRepository workflows,
    IOptionsMonitor<SendToIcEncOptions> enc, IOptionsMonitor<BathymetricSurfaceDeliveryOptions> bathymetry,
    BathymetricSurfaceService bathymetricCatalogue, IValidationResponseGenerator generator, IOptions<ValidationEmailOptions> emailOptions, EncCatalogueVersionFence versions, TimeProvider clock)
{
    internal async Task<Guid?> QueueMemberAsync(string datasetName, ProductSpecification specification, SendToIcEncMode mode, CancellationToken token) {
        var track = await workflows.GetTrackAsync(datasetName, specification, token);
        var revision = track is null ? null : await workflows.GetLatestRevisionIdAsync(track.Id, token);
        var version = await products.ReadElectronicProductVersionAsync(datasetName, specification.ToString(), token);
        if (track is not { IsManuallyFrozen: false, State: ProductState.ReadyForDistribution, CandidateEdition: { } edition, CandidateUpdate: { } update } ||
            revision is null || version?.Edition != track.PublishedEdition || version.Update != track.PublishedUpdate)
            return null;
        return await jobs.EnqueueWorkflowAsync(ScheduledJobType.PublishProduct, revision.Value.ToString("D"),
            new PublicationWork(datasetName, specification, revision.Value, edition, update, track.PublishedEdition, track.PublishedUpdate, mode, null, null), token);
    }

    internal async Task<Guid?> QueueExternalAsync(string name, Guid exportId, SendToIcEncMode mode, CancellationToken token) {
        if (mode != SendToIcEncMode.Simulation)
            return null;
        var version = await bathymetricCatalogue.ReadPublishedVersionAsync(name, token);
        return version?.Edition is { } edition && version.Update is { } update
            ? await jobs.EnqueueWorkflowAsync(ScheduledJobType.PublishProduct, exportId.ToString("D"),
                new PublicationWork(name, ProductSpecification.S102, exportId, 0, 0, edition, update, mode, null, null), token) : null;
    }

    internal Task<Guid> QueuePairAsync(string name, Guid packageId, EncPackageSendMember[] members, CancellationToken token, SendToIcEncMode mode = SendToIcEncMode.Simulation) =>
        jobs.EnqueueWorkflowAsync(ScheduledJobType.PublishProduct, packageId.ToString("D"),
            new PublicationWork(name, ProductSpecification.S101, Guid.Empty, 0, 0, 0, 0, mode, packageId, members), token);

    /// <summary>Queues each eligible paired simulation once without opening any live transfer capability.</summary>
    internal Task<JobReceipt?> ScheduleSimulationAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, ScheduledJobType.SchedulePublication, async (db, tx, _) => {
            if (enc.CurrentValue.Mode != SendToIcEncMode.Simulation || emailOptions.Value.Mode != ValidationEmailMode.Simulation)
                return false;

            var ready = await db.QueryAsync<ReadyMember>(new CommandDefinition("""
                WITH Eligible AS (
                SELECT ep.package_id AS PackageId, ep.source_dataset_name AS Source,
                    p.dataset_name AS DatasetName, t.product_specification AS Specification, ep.detected_at_utc AS Detected,
                    r.product_revision_id AS Revision, r.edition_number AS Edition, r.update_number AS [Update],
                    COUNT(*) OVER (PARTITION BY ep.package_id) AS MemberCount
                FROM dbo.EncPackage ep
                JOIN dbo.Product p ON p.dataset_name IN (ep.source_dataset_name, ep.s57_dataset_name)
                JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id AND
                    (t.product_specification = 'S101' AND p.dataset_name = ep.source_dataset_name OR
                     t.product_specification = 'S57' AND p.dataset_name = ep.s57_dataset_name)
                CROSS APPLY (SELECT TOP (1) r.product_revision_id, r.edition_number, r.update_number
                    FROM dbo.ProductRevision r WHERE r.product_export_track_id = t.product_export_track_id
                    ORDER BY r.created_at_utc DESC, r.product_revision_id DESC) r
                WHERE ep.s101_discarded = 0 AND ep.s57_discarded = 0 AND NULLIF(ep.error_message, '') IS NULL
                    AND t.state = @Ready AND r.edition_number = t.candidate_edition AND r.update_number = t.candidate_update
                    AND NOT EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WHERE h.product_export_track_id = t.product_export_track_id)
                    AND NOT EXISTS (SELECT 1 FROM dbo.EncPackageControl c WHERE c.source_dataset_name = ep.source_dataset_name AND c.is_paused = 1)
                    AND NOT EXISTS (SELECT 1 FROM dbo.ScheduledWorkflow w WHERE w.job_type = @Publish AND w.work_key = CONVERT(nvarchar(36), ep.package_id))
                )
                SELECT TOP (100) PackageId, Source, DatasetName, Specification, Revision, Edition, [Update]
                FROM Eligible WHERE MemberCount = 2 ORDER BY Detected, PackageId, Specification;
                """, new { Ready = (int)ProductState.ReadyForDistribution, Publish = (int)ScheduledJobType.PublishProduct }, tx, cancellationToken: token));
            foreach (var group in ready.GroupBy(member => member.PackageId)) {
                if (group.ToArray() is not [var first, var second])
                    continue;
                var members = new[] { first, second }.Select(member => new EncPackageSendMember(member.DatasetName,
                    Enum.Parse<ProductSpecification>(member.Specification), member.Edition, member.Update, member.Revision)).ToArray();
                await jobs.EnqueueWorkflowAsync(db, tx, ScheduledJobType.PublishProduct, group.Key.ToString("D"),
                    new PublicationWork(first.Source, ProductSpecification.S101, Guid.Empty, 0, 0, 0, 0, SendToIcEncMode.Simulation, group.Key, members), token);
            }
            return true;
        }, token);

    internal Task<PublicationDispatch?> PrepareAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<PublicationDispatch>(id, lease, sid, ScheduledJobType.PublishProduct, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            if (work is null || !ModeMatches(work))
                return null;
            if (work.Mode == SendToIcEncMode.Simulation)
                return new(true, null);
            if (!await IsCurrentAsync(work, token))
                return null;

            if (work.PackageId.HasValue) {
                var pair = await ReservePairAsync(db, tx, work, id, simulation: false, token);
                return pair is null ? null : new(false, null) { PairTransfers = pair.Select(d =>
                    new PublicationInput(d.Id, d.DatasetName, d.Specification.ToString(), d.Edition, d.Update)).ToArray() };
            }

            // Both the durable handoff and reservation commit while the lease row is locked.
            // A second Prepare cannot return bytes, including when the first response was lost.
            var delivery = await IcEncDeliveryRepository.ReserveScheduledAsync(db, tx, work.DatasetName, work.Specification, work.Edition,
                    work.Update, id.ToString("D"), clock.GetUtcNow().UtcDateTime, false, token, revisionId: work.RevisionOrExport);
            return delivery is null ? null : new(false, new(delivery.Id, delivery.DatasetName, delivery.Specification.ToString(),
                delivery.Edition, delivery.Update));
        }, token);

    /// <summary>Revalidates the live publication observation after bytes have been staged locally.</summary>
    internal async Task<bool> IsTransferCurrentAsync(Guid id, JobLease lease, string sid, CancellationToken token) {
        var work = await jobs.ReadWorkflowAsync<PublicationWork>(id, lease, sid, ScheduledJobType.PublishProduct, token);
        return work is not null && ModeMatches(work) &&
            (work.Mode == SendToIcEncMode.Simulation || await IsCurrentAsync(work, token));
    }

    internal async Task<JobReceipt?> SubmitAsync(Guid id, string sid, PublicationResult result, CancellationToken token) {
        if (result.DeliveryId == Guid.Empty)
            return null;
        // A paired receipt is durable before the next provider handoff. Singular publication commits its receipt with job completion.
        var paired = await jobs.ReadWorkflowAsync<PublicationWork>(id, result.Lease, sid, ScheduledJobType.PublishProduct, token);
        if (paired?.PackageId is not null)
            return await jobs.UseWorkflowAsync<JobReceipt>(id, result.Lease, sid, ScheduledJobType.PublishProduct, async (db, tx, _) =>
                await RecordTransferAsync(db, tx, id, result, token) ? new(ScheduledJobState.Running) : null, token);
        return await jobs.CompleteWorkflowAsync(id, result.Lease, sid, ScheduledJobType.PublishProduct, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            return work is { Mode: SendToIcEncMode.Live, PackageId: null } && await RecordTransferAsync(db, tx, id, result, token);
        }, token, ScheduledJobRepository.HashWorkflowResult(result));
    }

    /// <summary>Completes the paired job after all its provider outcomes have been durably recorded.</summary>
    internal Task<JobReceipt?> FinishPairAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, ScheduledJobType.PublishProduct, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            if (work is not { Mode: SendToIcEncMode.Live, PackageId: not null })
                return false;
            return await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductIcEncDelivery WHERE job_id = @JobId)
                    AND NOT EXISTS (SELECT 1 FROM dbo.ProductIcEncDelivery WHERE job_id = @JobId AND status = 'Sending')
                    THEN 1 ELSE 0 END);
                """, new { JobId = id.ToString("D") }, tx, cancellationToken: token));
        }, token);

    private static Task<bool> RecordTransferAsync(SqlConnection db, SqlTransaction tx, Guid id, PublicationResult result, CancellationToken token) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            UPDATE dbo.ProductIcEncDelivery
            SET status = @Status, completed_at_utc = SYSUTCDATETIME(), error_message = @Error
            WHERE delivery_id = @DeliveryId AND job_id = @JobId AND is_simulation = 0 AND status = 'Sending';
            SELECT CONVERT(bit, CASE WHEN @@ROWCOUNT = 1 OR EXISTS (
                SELECT 1 FROM dbo.ProductIcEncDelivery WHERE delivery_id = @DeliveryId AND job_id = @JobId
                AND is_simulation = 0 AND (status = @Status OR @Status = 'Delivered' AND status IN ('Accepted', 'Rejected'))
            ) THEN 1 ELSE 0 END);
            """, new { result.DeliveryId, JobId = id.ToString("D"), Status = result.Delivered ? "Delivered" : "Uncertain",
                Error = result.Delivered ? null : "Verify the provider intake before permitting a new submission." }, tx, cancellationToken: token));

    internal Task<JobReceipt?> SimulateAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, ScheduledJobType.PublishProduct, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<PublicationWork>(payload);
            if (work?.Mode != SendToIcEncMode.Simulation || !ModeMatches(work))
                return false;

            var now = clock.GetUtcNow();
            var jobId = id.ToString("D");
            if (work.Specification == ProductSpecification.S102)
                return await IsCurrentAsync(work, token) && await ProductExternalExportRepository.ReserveDeliveryAsync(db, tx,
                    work.DatasetName, work.Specification, work.RevisionOrExport, work.PublishedEdition, work.PublishedUpdate, jobId, true, token, loadExchangeSet: false) is not null;

            if (emailOptions.Value.Mode != ValidationEmailMode.Simulation)
                return false;

            IReadOnlyList<IcEncDelivery>? deliveries;
            if (work.PackageId.HasValue)
                deliveries = await ReservePairAsync(db, tx, work, id, simulation: true, token);
            else {
                if (!await IsCurrentAsync(work, token))
                    return false;
                var delivery = await IcEncDeliveryRepository.ReserveScheduledAsync(db, tx, work.DatasetName, work.Specification, work.Edition,
                    work.Update, jobId, now.UtcDateTime, true, token, revisionId: work.RevisionOrExport);
                if (delivery is null)
                    return false;
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.ProductIcEncDelivery SET status = 'Delivered', completed_at_utc = SYSUTCDATETIME()
                    WHERE delivery_id = @Id AND is_simulation = 1 AND status = 'Sending';
                    """, new { delivery.Id }, tx, cancellationToken: token));
                deliveries = [delivery];
            }
            if (deliveries is null)
                return false;
            foreach (var delivery in deliveries) {
                var key = $"workflow-send:{jobId}:{delivery.Specification}";
                var candidate = new ValidationSimulationCandidate(delivery.RevisionId, delivery.TrackId, delivery.DatasetName,
                    delivery.Specification.ToString(), delivery.Edition, delivery.Update, delivery.ExchangeSet);
                var captured = generator.Generate(candidate, key, now);
                var file = captured.SimulatedOutgoingFile! with { DeliveryId = delivery.Id, SentAtUtc = delivery.ReservedAtUtc, IsSimulation = true };
                await ValidationEmailRepository.InsertEvidenceAsync(db, tx, ValidationEmailRepository.SimulationMailboxKey,
                    captured with { SimulatedOutgoingFile = file, SimulationWorkflow = true }, now.UtcDateTime, token);
            }
            return true;
        }, token);

    private async Task<IReadOnlyList<IcEncDelivery>?> ReservePairAsync(SqlConnection db, SqlTransaction tx, PublicationWork work,
        Guid jobId, bool simulation, CancellationToken token) {
        if (work.PackageId is not Guid packageId || work.Members is not { Length: 2 } members)
            return null;
        var s101 = members.SingleOrDefault(m => m.Specification == ProductSpecification.S101);
        var s57 = members.SingleOrDefault(m => m.Specification == ProductSpecification.S57);
        if (s101 is null || s57 is null)
            return null;
        var active = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.EncPackage p WITH (UPDLOCK, HOLDLOCK)
            WHERE p.package_id = @PackageId AND p.source_dataset_name = @S101 AND p.s57_dataset_name = @S57
              AND p.s101_discarded = 0 AND p.s57_discarded = 0 AND NULLIF(LTRIM(RTRIM(p.error_message)), '') IS NULL
              AND NOT EXISTS (SELECT 1 FROM dbo.EncPackageControl c WITH (UPDLOCK, HOLDLOCK)
                  WHERE c.source_dataset_name = p.source_dataset_name AND c.is_paused = 1);
            """, new { PackageId = packageId, S101 = s101.DatasetName, S57 = s57.DatasetName }, tx, cancellationToken: token));
        if (active != 1)
            return null;
        var jobKey = jobId.ToString("D");
        // Prepare is one-time even when the response was lost. The operator owns uncertain provider recovery.
        if (await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.ProductIcEncDelivery WITH (UPDLOCK, HOLDLOCK) WHERE job_id = @Job;
            """, new { Job = jobKey }, tx, cancellationToken: token)) != 0)
            return null;
        if (!await IsCurrentAsync(work, token))
            return null;

        var deliveries = new List<IcEncDelivery>(2);
        foreach (var member in members.OrderBy(m => m.Specification)) {
            var settled = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT CONVERT(bit, CASE WHEN EXISTS (
                    SELECT 1 FROM dbo.ProductIcEncDelivery d WITH (UPDLOCK, HOLDLOCK)
                    JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) ON t.product_export_track_id = d.product_export_track_id
                    JOIN dbo.Product p ON p.product_id = t.product_id
                    JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id
                    WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification
                      AND d.product_revision_id = @RevisionId AND d.is_simulation = @Simulation
                      AND (d.status = 'Accepted' AND t.state = @Accepted OR d.status = 'Delivered' AND t.state = @InTransit)
                      AND t.candidate_edition = r.edition_number AND t.candidate_update = r.update_number AND
                      r.product_revision_id = (SELECT TOP (1) newer.product_revision_id FROM dbo.ProductRevision newer
                          WHERE newer.product_export_track_id = t.product_export_track_id ORDER BY created_at_utc DESC, product_revision_id DESC)
                    ) THEN 1 ELSE 0 END);
                """, new { member.DatasetName, Specification = member.Specification.ToString(), member.RevisionId,
                    Simulation = simulation, Accepted = ProductState.AcceptedForDistribution, InTransit = ProductState.InTransit }, tx, cancellationToken: token));
            if (settled)
                continue;
            var delivery = await IcEncDeliveryRepository.ReserveScheduledAsync(db, tx, member.DatasetName, member.Specification, member.Edition,
                member.Update, jobKey, clock.GetUtcNow().UtcDateTime, simulation, token, packageId, member.RevisionId);
            if (delivery is null)
                return null;
            deliveries.Add(delivery);
        }
        if (simulation && deliveries.Count > 0) {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ProductIcEncDelivery SET status = 'Delivered', completed_at_utc = SYSUTCDATETIME()
                WHERE job_id = @Job AND is_simulation = 1 AND status = 'Sending';
                """, new { Job = jobKey }, tx, cancellationToken: token));
        }
        return deliveries.Count > 0 ? deliveries : null;
    }

    private bool ModeMatches(PublicationWork work) =>
        work.Specification == ProductSpecification.S102 ? work.Mode == SendToIcEncMode.Simulation && bathymetry.CurrentValue.AllowsRequest(work.Mode) : enc.CurrentValue.Mode == work.Mode;

    private async Task<bool> IsCurrentAsync(PublicationWork work, CancellationToken token) {
        if (work.PackageId is Guid packageId && work.Members is { Length: 2 } members) {
            // Validate both exact reservations against the current S-128 pair before each provider handoff.
            foreach (var member in members) {
                var export = await jobs.FindEncExportAsync(member.RevisionId, token);
                if (export is not Guid exportId || await jobs.ReadEncPlanAsync(exportId, token) is not { } plan ||
                    plan.PackageId != packageId || !await versions.IsCurrentAsync(exportId, plan, token))
                    return false;
            }
            return true;
        }
        var version = work.Specification == ProductSpecification.S102 ? await bathymetricCatalogue.ReadPublishedVersionAsync(work.DatasetName, token)
            : await products.ReadElectronicProductVersionAsync(work.DatasetName, work.Specification.ToString(), token);
        return version?.Edition == work.PublishedEdition && version.Update == work.PublishedUpdate;
    }

    private sealed record ReadyMember(Guid PackageId, string Source, string DatasetName, string Specification, Guid Revision, int Edition, int Update);

    internal sealed record PublicationWork(string DatasetName, ProductSpecification Specification, Guid RevisionOrExport,
        int Edition, int Update, int PublishedEdition, int PublishedUpdate, SendToIcEncMode Mode, Guid? PackageId, EncPackageSendMember[]? Members);
}
