using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Operations;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Only an explicit operator request may restart exhausted catalogue work.</summary>
internal enum CatalogueRequest
{
    /// <summary>Record acceptance and queue once, even when a provider repeats a decision.</summary>
    Acceptance,
    /// <summary>Check action availability without changing the queue.</summary>
    Inspect,
    /// <summary>Return active work or queue eligible work.</summary>
    Operator
}

public sealed partial class ScheduledJobRepository
{
    /// <summary>Admits delivery under the same package and track locks as operator controls, before a worker can claim it.</summary>
    internal async Task<Guid?> QueuePublicationAsync(ScheduledPublication.PublicationWork work, CancellationToken token, string? snapshot = null) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        if (work.Members.Length == 0 || work.Members.Select(m => m.Specification).Distinct().Count() != work.Members.Length) return null;
        EncPackage? package = null;
        if (work.PackageId is Guid packageId) {
            if (work.Specification != ProductSpecification.S101) return null;
            package = await db.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition(EncPackageRepository.SelectHeaderSql +
                " WITH (UPDLOCK, HOLDLOCK) WHERE package_id = @PackageId AND source_dataset_name = @Name;",
                new { PackageId = packageId, Name = work.DatasetName }, tx, cancellationToken: token));
            if (package is null || !ProductActionService.PackageAllowsPublication(package)) return null;
        }
        else if (work.Specification != ProductSpecification.S102 || work.Members.Length != 1) return null;

        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, package is null ? work.Members.Select(m => m.DatasetName).ToArray() : PackageNames(package), token);
        if (snapshot is not null && (package is null || snapshot != ActionSnapshot.Package(package, tracks))) return null;
        if (package is not null && !MatchesPublicationMembers(package, tracks, work)) return null;
        foreach (var member in work.Members) {
            var track = tracks.SingleOrDefault(t => t.ProductSpecification == member.Specification && t.DatasetName.Equals(member.DatasetName, StringComparison.OrdinalIgnoreCase));
            if (track is null || !ProductActionService.CanPublishMember(track) || track.LatestRevisionId != member.RevisionId ||
                track.CandidateEdition != member.Edition || track.CandidateUpdate != member.Update ||
                package is null && (track.ProductSpecification != ProductSpecification.S102 || track.PublishedEdition != work.PublishedEdition || track.PublishedUpdate != 0)) return null;
        }
        var type = package is null ? ScheduledJobType.PublishBathymetricSurface : ScheduledJobType.PublishDataset;
        var key = package?.Id.ToString("D") ?? work.Members[0].RevisionId.ToString("D");
        var id = await EnqueueWorkflowAsync(db, tx, type, key, work, token, package?.Id, package is null ? work.Members[0].RevisionId : null);
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    /// <summary>Serializes automatic and manual admission for one immutable accepted revision set.
    /// The caller owns the acceptance or operator transaction and has verified the payload.</summary>
    /// <typeparam name="T">Accepted package or surface plan persisted for the Scheduler.</typeparam>
    /// <param name="db">Open System database connection.</param>
    /// <param name="tx">Transaction holding the candidate locks.</param>
    /// <param name="payload">Verified work matching the revision identities.</param>
    /// <param name="revisionId">S-101 source or S-102 surface revision.</param>
    /// <param name="packageId">Current ENC build, absent for standalone surfaces.</param>
    /// <param name="relatedRevisionId">Paired S-57 revision when present.</param>
    /// <param name="request">Distinguishes duplicate acceptance from a deliberate operator restart.</param>
    /// <param name="canStart">Whether track state permits a new job.</param>
    /// <param name="token">Cancels SQL admission before commit.</param>
    /// <returns>Job ID, revision ID for a successful inspection, or null when ineligible.</returns>
    internal async Task<Guid?> AdmitCatalogueAsync<T>(SqlConnection db, SqlTransaction tx, T payload, Guid revisionId, Guid? packageId,
        Guid? relatedRevisionId, CatalogueRequest request, bool canStart, CancellationToken token) {
        const ScheduledJobType type = ScheduledJobType.CatalogueDataset;
        var key = packageId?.ToString("D") ?? "S102/" + revisionId.ToString("D");
        var previous = await db.QuerySingleOrDefaultAsync<CatalogueAttempt>(new CommandDefinition("""
            SELECT TOP (1) job_id AS JobId, state AS State,
                CONVERT(bit, CASE WHEN state IN (3,4,5) AND finished_at_utc IS NOT NULL AND
                  (last_failure IS NULL OR last_failure <> @Expired OR DATEADD(second,30,finished_at_utc) <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
                  THEN 1 ELSE 0 END) AS CanRestart
            FROM dbo.Job WITH (UPDLOCK, HOLDLOCK)
            WHERE job_type = @Type AND revision_id = @RevisionId
              AND (package_id = @PackageId OR package_id IS NULL AND @PackageId IS NULL)
              AND (related_revision_id = @RelatedRevisionId OR related_revision_id IS NULL AND @RelatedRevisionId IS NULL)
            ORDER BY CASE WHEN finished_at_utc IS NULL THEN 0 ELSE 1 END, created_at_utc DESC, job_id DESC;
            """, new { Type = type, RevisionId = revisionId, PackageId = packageId, RelatedRevisionId = relatedRevisionId,
                Expired = JobFailureCode.LeaseExpired }, tx, cancellationToken: token));
        if (previous is not null) {
            if (request == CatalogueRequest.Acceptance) return previous.JobId;
            if (previous.State is ScheduledJobState.Pending or ScheduledJobState.Running)
                return request == CatalogueRequest.Operator ? previous.JobId : null;
            if (!previous.CanRestart) return null;
        }
        // Never attach an operator to a different candidate that happens to share a package key.
        if (!canStart || await FindActiveWorkflowAsync(db, tx, type, key, token) is not null) return null;
        if (request == CatalogueRequest.Inspect) return revisionId;
        return await InsertWorkflowAsync(db, tx, type, key, payload, null, token, packageId, revisionId, relatedRevisionId);
    }

    /// <summary>Latest job for an exact accepted revision set under the admission lock.</summary>
    private sealed class CatalogueAttempt
    {
        /// <summary>Identity returned for repeated active requests.</summary>
        public Guid JobId { get; set; }
        /// <summary>Distinguishes active work from terminal attempts.</summary>
        public ScheduledJobState State { get; set; }
        /// <summary>Whether a failed attempt has cleared its lease expiry delay.</summary>
        public bool CanRestart { get; set; }
    }

    /// <summary>Recognizes a replay after finalization retired the candidates and removed the ENC package.
    /// Requires the latest accepted revisions and a completed job; live delivery also requires matching published tracks.</summary>
    /// <param name="name">Canonical source or standalone dataset name.</param>
    /// <param name="specification">S-101 or S-102.</param>
    /// <param name="packageId">Optional observed build that must match the completed job.</param>
    /// <param name="token">Cancels the SQL lookup.</param>
    /// <returns>Whether SQL still represents the previously completed live or simulated catalogue operation.</returns>
    internal async Task<bool> IsCataloguedAsync(string name, ProductSpecification specification, Guid? packageId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        return await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            WITH published AS (
                SELECT p.dataset_name, t.product_specification, latest.product_revision_id
                FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
                CROSS APPLY (SELECT TOP (1) r.product_revision_id, r.edition_number, r.update_number
                    FROM dbo.ProductRevision r WHERE r.product_export_track_id = t.product_export_track_id
                    ORDER BY r.created_at_utc DESC, r.product_revision_id DESC) latest
                WHERE t.state = @Idle AND t.candidate_edition IS NULL AND t.candidate_update IS NULL
                  AND EXISTS (SELECT 1 FROM dbo.ProductDelivery d JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id
                              WHERE d.product_revision_id = latest.product_revision_id
                              AND d.product_export_track_id = t.product_export_track_id AND d.status = 'Accepted'
                              AND (TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')) = @Simulation
                                   OR (TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')) = @Live
                                       AND t.published_edition = latest.edition_number AND t.published_update = latest.update_number)))
            )
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Job j JOIN published src ON src.product_revision_id = j.revision_id
                WHERE src.dataset_name = @Name AND src.product_specification = @Specification
                  AND j.job_type = @Type AND j.state = @Succeeded AND j.finished_at_utc IS NOT NULL
                  AND (@PackageId IS NULL OR j.package_id = @PackageId)
                  AND ((@Specification = 'S102' AND j.package_id IS NULL AND j.related_revision_id IS NULL)
                    OR (@Specification = 'S101' AND j.package_id IS NOT NULL
                        AND NOT EXISTS (SELECT 1 FROM dbo.EncPackage WHERE source_dataset_name = @Name)
                        AND (j.related_revision_id IS NULL OR EXISTS (SELECT 1 FROM published peer
                            WHERE peer.product_revision_id = j.related_revision_id AND peer.product_specification = 'S57'))))
            ) THEN 1 ELSE 0 END);
            """, new { Name = name, Specification = specification.ToString(), PackageId = packageId, Idle = ProductState.Idle,
                Type = ScheduledJobType.CatalogueDataset, Succeeded = ScheduledJobState.Succeeded,
                Simulation = SendToIcEncMode.Simulation, Live = SendToIcEncMode.Live }, cancellationToken: token));
    }

    /// <summary>Checks or queues accepted ENC candidates under the package and member locks.</summary>
    internal async Task<Guid?> CatalogueEncAsync(string name, Guid packageId, bool enqueue, CancellationToken token, string? snapshot = null) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        var package = await db.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition(EncPackageRepository.SelectHeaderSql +
            " WITH (UPDLOCK, HOLDLOCK) WHERE package_id = @PackageId AND source_dataset_name = @Name;",
            new { PackageId = packageId, Name = name }, tx, cancellationToken: token));
        if (package is null || !ProductActionService.PackageAllowsPublication(package)) return null;
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, PackageNames(package), token);
        if (snapshot is not null && snapshot != ActionSnapshot.Package(package, tracks)) return null;
        var s101 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S101 && t.DatasetName.Equals(package.SourceDatasetName, StringComparison.OrdinalIgnoreCase));
        var s57 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S57 && t.DatasetName.Equals(package.S57DatasetName, StringComparison.OrdinalIgnoreCase));
        var eligible = ProductActionService.PackageActions(package, s101, s57, new(true, false, false)).Contains(ProductAction.CatalogueDataset);
        var work = await EncPackageAcknowledgementRepository.ReadAcceptedWorkAsync(db, tx, packageId, token);
        if (work is null || work.Mode is not (SendToIcEncMode.Live or SendToIcEncMode.Simulation))
            return null;
        var id = await AdmitCatalogueAsync(db, tx, work, work.S101RevisionId, packageId, work.S57RevisionId,
            enqueue ? CatalogueRequest.Operator : CatalogueRequest.Inspect, eligible, token);
        if (!enqueue || id is null) return id;
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    /// <summary>Returns all package identities, not merely the members selected for this transfer.</summary>
    internal static string[] PackageNames(EncPackage package) => package.S57DatasetName is { } mapped
        ? [package.SourceDatasetName, mapped] : [package.SourceDatasetName];

    /// <summary>Compares the exact persisted delivery intent with the current outstanding subset under workflow locks.</summary>
    internal static bool MatchesPublicationMembers(EncPackage package, ProductExportTrackRecord[] tracks, ScheduledPublication.PublicationWork work) {
        var s101 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S101 && t.DatasetName.Equals(package.SourceDatasetName, StringComparison.OrdinalIgnoreCase));
        var s57 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S57 && t.DatasetName.Equals(package.S57DatasetName, StringComparison.OrdinalIgnoreCase));
        var outstanding = ProductActionService.PublicationMembers(package, s101, s57, work.Mode);
        return outstanding.Length > 0 && outstanding.Length == work.Members.Length && outstanding.All(t => work.Members.Count(m =>
            m.Specification == t.ProductSpecification && m.DatasetName.Equals(t.DatasetName, StringComparison.OrdinalIgnoreCase) &&
            m.RevisionId == t.LatestRevisionId && m.Edition == t.CandidateEdition && m.Update == t.CandidateUpdate) == 1);
    }
}
