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
            package = await db.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition(EncPackageRepository.SelectHeaderSql +
                " WITH (UPDLOCK, HOLDLOCK) WHERE package_id = @PackageId AND source_dataset_name = @Name;",
                new { PackageId = packageId, Name = work.DatasetName }, tx, cancellationToken: token));
            if (package is null || !ProductActionService.PackageAllowsPublication(package)) return null;
        }
        else if (work.Specification != ProductSpecification.S102 || work.Members.Length != 1) return null;

        var tracks = await ProductRepository.ReadActionTracksAsync(db, tx, work.Members.Select(m => m.DatasetName).ToArray(), token);
        if (package is not null) {
            var s101 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S101 && t.DatasetName.Equals(package.SourceDatasetName, StringComparison.OrdinalIgnoreCase));
            var s57 = tracks.SingleOrDefault(t => t.ProductSpecification == ProductSpecification.S57 && t.DatasetName.Equals(package.S57DatasetName, StringComparison.OrdinalIgnoreCase));
            if (!ProductActionService.PackageActions(package, s101, s57, new(false, true, false)).Contains(ProductAction.Publish) ||
                work.Members.Length != (package.S57DatasetName is null ? 1 : 2)) return null;
        }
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
}
