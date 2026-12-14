using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Operations;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    /// <summary>Admits delivery under the same package and track locks as operator controls, before a worker can claim it.</summary>
    internal async Task<Guid?> QueuePublicationAsync(ScheduledPublication.PublicationWork work, CancellationToken token) {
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
        if (package is not null && !MatchesPublicationMembers(package, tracks, work)) return null;
        foreach (var member in work.Members) {
            var track = tracks.SingleOrDefault(t => t.ProductSpecification == member.Specification && t.DatasetName.Equals(member.DatasetName, StringComparison.OrdinalIgnoreCase));
            if (track is null || !ProductActionService.CanPublishMember(track) || track.LatestRevisionId != member.RevisionId ||
                track.CandidateEdition != member.Edition || track.CandidateUpdate != member.Update ||
                package is null && (track.ProductSpecification != ProductSpecification.S102 || track.PublishedEdition != work.PublishedEdition)) return null;
        }
        var type = package is null ? ScheduledJobType.PublishBathymetricSurface : ScheduledJobType.PublishDataset;
        var key = package?.Id.ToString("D") ?? work.Members[0].RevisionId.ToString("D");
        var id = await EnqueueWorkflowAsync(db, tx, type, key, work, token, package?.Id, package is null ? work.Members[0].RevisionId : null);
        await tx.CommitAsync(CancellationToken.None);
        return id;
    }

    /// <summary>Checks or queues exceptional registration recovery under the package and member locks.</summary>
    internal async Task<Guid?> RecoverRegistrationAsync(string name, Guid packageId, bool simulation, bool enqueue, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        var package = await db.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition(EncPackageRepository.SelectHeaderSql +
            " WITH (UPDLOCK, HOLDLOCK) WHERE package_id = @PackageId AND source_dataset_name = @Name;",
            new { PackageId = packageId, Name = name }, tx, cancellationToken: token));
        if (package is null || !ProductActionService.PackageAllowsPublication(package)) return null;
        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, PackageNames(package), token);
        var s101 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S101 && t.DatasetName.Equals(package.SourceDatasetName, StringComparison.OrdinalIgnoreCase));
        var s57 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S57 && t.DatasetName.Equals(package.S57DatasetName, StringComparison.OrdinalIgnoreCase));
        if (!ProductActionService.PackageActions(package, s101, s57, new(true, false, false)).Contains(ProductAction.RetryRegistration)) return null;
        var work = await EncPackageAcknowledgementRepository.ReadAcceptedWorkAsync(db, tx, packageId, token);
        if (work is null || work.Mode is not (SendToIcEncMode.Live or SendToIcEncMode.Simulation) || (work.Mode == SendToIcEncMode.Simulation) != simulation)
            return null;
        var previous = await EncPackageAcknowledgementRepository.LatestApplicationJobAsync(db, tx, work, token);
        if (previous is null || await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM dbo.Job WITH (UPDLOCK, HOLDLOCK) WHERE job_id = @Id AND state IN (3, 4, 5)
              AND finished_at_utc IS NOT NULL AND (last_failure IS NULL OR last_failure <> @Expired
                OR DATEADD(second, 30, finished_at_utc) <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'));
            """, new { Id = previous, Expired = JobFailureCode.LeaseExpired }, tx, cancellationToken: token)) != 1) return null;
        if (!enqueue) return previous;
        var id = await EnqueueWorkflowAsync(db, tx, ScheduledJobType.ApplyAcceptedDataset, packageId.ToString("D"), work, token,
            packageId, work.S101RevisionId, work.S57RevisionId);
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
