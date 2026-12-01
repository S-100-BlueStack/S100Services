using System.Text.Json;
using Dapper;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Services.Operations;

/// <summary>Discards exact candidate state without touching immutable artifacts or provider evidence.</summary>
public sealed class ScheduledDiscard(ScheduledJobRepository jobs, IProductWorkflowRepository workflows, TimeProvider clock)
{
    internal Task<Guid> QueuePackageAsync(Guid package, string actor, CancellationToken token) =>
        jobs.EnqueueWorkflowAsync(ScheduledJobType.DiscardCandidate, package.ToString("D"), new DiscardWork(package, null, null, actor), token);

    internal async Task<Guid?> QueueMemberAsync(string name, ProductSpecification specification, string actor, CancellationToken token) {
        var track = await workflows.GetTrackAsync(name, specification, token);
        if (track is null || track.IsManuallyFrozen ||
            !ProductCandidateRecovery.CanDiscard(track.State, track.CandidatePreviousState, track.CandidateEdition, track.CandidateUpdate))
            return null;
        var revision = await workflows.GetLatestRevisionIdAsync(track.Id, token);
        if (revision is null)
            return null;
        return await jobs.EnqueueWorkflowAsync(ScheduledJobType.DiscardCandidate, revision.Value.ToString("D"),
            new DiscardWork(null, track.Id, revision, actor), token);
    }

    internal Task<JobReceipt?> ExecuteAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, ScheduledJobType.DiscardCandidate, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<DiscardWork>(payload);
            if (work is null)
                return false;
            var now = clock.GetUtcNow().UtcDateTime;
            if (work.Package is Guid packageId)
                return (await EncPackageRepository.DiscardScheduledAsync(db, tx, packageId,
                    work.Actor, now, preserveScanBound: false, token)).Status == EncPackageDiscardStatus.Discarded;
            if (work.Track is not Guid trackId || work.Revision is not Guid revisionId)
                return false;

            var exactStandalone = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT COUNT(*) FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
                JOIN dbo.Product p ON p.product_id = t.product_id
                CROSS APPLY (SELECT TOP (1) r.product_revision_id FROM dbo.ProductRevision r WITH (UPDLOCK, HOLDLOCK)
                    WHERE r.product_export_track_id = t.product_export_track_id
                    ORDER BY r.created_at_utc DESC, r.product_revision_id DESC) r
                WHERE t.product_export_track_id = @TrackId AND r.product_revision_id = @RevisionId
                AND NOT EXISTS (SELECT 1 FROM dbo.EncPackage ep WITH (UPDLOCK, HOLDLOCK)
                    WHERE (ep.source_dataset_name = p.dataset_name AND t.product_specification = 'S101')
                    OR (ep.s57_dataset_name = p.dataset_name AND t.product_specification = 'S57'));
                """, new { TrackId = trackId, RevisionId = revisionId }, tx, cancellationToken: token));
            if (exactStandalone != 1)
                return false;
            await ProductRepository.DiscardCandidateAsync(db, tx, trackId, work.Actor, now, token);
            return true;
        }, token);

    private sealed record DiscardWork(Guid? Package, Guid? Track, Guid? Revision, string Actor);
}
