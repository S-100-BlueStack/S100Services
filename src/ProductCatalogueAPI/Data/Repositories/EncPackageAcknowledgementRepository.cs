using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using Dapper;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Contracts;
using System.Data;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Records verified IC-ENC notices independently of their email or Swagger source.</summary>
public interface IEncPackageAcknowledgementRepository
{
    /// <summary>Applies one exact acceptance or rejection and returns whether both current products are accepted.</summary>
    Task<IcEncAcknowledgementResult?> RecordAsync(IcEncAcknowledgement acknowledgement, DateTime nowUtc, CancellationToken cancellationToken);
}

/// <summary>Uses the exact candidate revision bound to a delivered transfer; an old notice cannot accept a newer candidate.</summary>
public sealed class EncPackageAcknowledgementRepository(DbConnectionFactory connectionFactory, ScheduledJobRepository jobs) : IEncPackageAcknowledgementRepository
{
    public async Task<IcEncAcknowledgementResult?> RecordAsync(IcEncAcknowledgement acknowledgement, DateTime nowUtc, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(acknowledgement);
        if (acknowledgement.Source == IcEncAcknowledgementSource.Simulation)
            return null; // Only the leased simulated publication receipt may supply synthetic evidence.
        await using var connection = (SqlConnection)connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var result = await RecordInTransactionAsync(connection, transaction, jobs, acknowledgement, nowUtc, cancellationToken);
        if (result is not null)
            await transaction.CommitAsync(CancellationToken.None);
        return result;
    }

    /// <summary>Records a decision in the caller's transaction, including automatic acceptance of a simulated receipt.</summary>
    internal static async Task<IcEncAcknowledgementResult?> RecordInTransactionAsync(SqlConnection connection, SqlTransaction transaction,
        ScheduledJobRepository jobs, IcEncAcknowledgement acknowledgement, DateTime nowUtc, CancellationToken cancellationToken) {
        var deliveries = (await connection.QueryAsync<AcknowledgementRow>(new CommandDefinition("""
            SELECT d.delivery_id AS DeliveryId, d.status AS Status, d.product_revision_id AS RevisionId,
                   d.source_event_id AS SourceEventId,
                   COALESCE(TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')), 2) AS Mode,
                   t.product_export_track_id AS TrackId, t.state AS State,
                   t.candidate_edition AS Edition, t.candidate_update AS [Update],
                   t.published_edition AS BaseEdition, t.published_update AS BaseUpdate,
                   r.edition_number AS RevisionEdition, r.update_number AS RevisionUpdate,
                   ep.package_id AS PackageId, ep.source_dataset_name AS PackageName, ep.s57_discarded AS S57Discarded, ep.s101_discarded AS S101Discarded
            FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.Product p ON p.product_id = t.product_id
            JOIN dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK) ON d.product_export_track_id = t.product_export_track_id
            JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id AND r.product_export_track_id = t.product_export_track_id
            JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id
            LEFT JOIN dbo.EncPackage ep WITH (UPDLOCK, HOLDLOCK)
                ON (t.product_specification = 'S57' AND ep.s57_dataset_name = p.dataset_name)
                OR (t.product_specification = 'S101' AND ep.source_dataset_name = p.dataset_name)
            WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification
              AND r.edition_number = @Edition AND r.update_number = @Update
              AND d.delivery_id = @DeliveryId
              AND d.status IN ('Delivered', 'Accepted', 'Rejected');
            """, new { acknowledgement.DatasetName, Specification = acknowledgement.Specification.ToString(),
                acknowledgement.Edition, acknowledgement.Update, acknowledgement.DeliveryId }, transaction, cancellationToken: cancellationToken))).ToArray();

        if (deliveries is not [var delivery])
            return null;
        // Real notices cannot accept simulated deliveries, and synthetic notices cannot accept real ones.
        if (delivery.Mode != (acknowledgement.Source == IcEncAcknowledgementSource.Simulation ? SendToIcEncMode.Simulation : SendToIcEncMode.Live) ||
            (acknowledgement.Source == IcEncAcknowledgementSource.Simulation && acknowledgement.Decision != IcEncDecision.Accepted))
            return null;
        var status = acknowledgement.Decision.ToString();
        var expectedState = acknowledgement.Decision == IcEncDecision.Accepted ? ProductState.AcceptedForDistribution : ProductState.Rejected;
        if (delivery.Status == status &&
            (delivery.PackageId is null && (acknowledgement.Specification != ProductSpecification.S102 || delivery.State != expectedState) ||
             delivery.Edition != delivery.RevisionEdition || delivery.Update != delivery.RevisionUpdate)) {
            return new IcEncAcknowledgementResult(delivery.DeliveryId, null, false, true);
        }
        if ((delivery.PackageId is null && acknowledgement.Specification != ProductSpecification.S102) || delivery.S57Discarded || delivery.S101Discarded ||
            delivery.Edition != delivery.RevisionEdition || delivery.Update != delivery.RevisionUpdate)
            return null;

        var latest = await connection.QuerySingleAsync<Guid>(new CommandDefinition("""
            SELECT TOP 1 product_revision_id FROM dbo.ProductRevision
            WHERE product_export_track_id = @TrackId ORDER BY created_at_utc DESC, product_revision_id DESC;
            """, new { delivery.TrackId }, transaction, cancellationToken: cancellationToken));
        if (latest != delivery.RevisionId)
            return null;

        var alreadyRecorded = delivery.Status == status && delivery.State == expectedState;
        if (!alreadyRecorded && (delivery.Status != "Delivered" || delivery.State != ProductState.InTransit))
            return null; // Conflicting or stale notices require review; never reverse an acknowledgement.
        // The mailbox may later receive the same outcome after an operator used the fallback.
        // Keep the original evidence and treat an identical decision for this exact revision as a replay.

        if (!alreadyRecorded) {
            var rejectionMessage = acknowledgement.Decision == IcEncDecision.Rejected
                ? string.IsNullOrWhiteSpace(acknowledgement.Reason)
                    ? "IC-ENC rejected this candidate. Review the notice before discarding or rebuilding it."
                    : acknowledgement.Reason.Trim()
                : null;
            var changed = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ProductDelivery
                SET status = @Status, acknowledged_at_utc = @NowUtc, acknowledgement_source = @Source,
                    source_event_id = @SourceEventId, notice_reference = @NoticeReference, rejection_reason = @Reason
                WHERE delivery_id = @DeliveryId AND status = 'Delivered';
                """, new { delivery.DeliveryId, Status = status, NowUtc = nowUtc,
                    // The mode in the immutable delivery job identifies simulation. No external evidence source exists.
                    Source = acknowledgement.Source == IcEncAcknowledgementSource.Simulation ? null : acknowledgement.Source.ToString(), acknowledgement.SourceEventId,
                    acknowledgement.NoticeReference, Reason = acknowledgement.Reason }, transaction, cancellationToken: cancellationToken));
            if (changed != 1)
                throw new InvalidOperationException("The IC-ENC delivery changed during acknowledgement.");
            changed = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ProductExportTrack
                SET state = @State, updated_at_utc = @NowUtc
                WHERE product_export_track_id = @TrackId AND state = @InTransit;
                """, new { delivery.TrackId, NowUtc = nowUtc, State = expectedState,
                    InTransit = ProductState.InTransit
                }, transaction, cancellationToken: cancellationToken));
            if (changed != 1)
                throw new InvalidOperationException("The IC-ENC product changed during acknowledgement.");
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ProductStateHistory
                    (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc, error_code, error_message)
                VALUES (@HistoryId, @TrackId, @State, @Edition, @Update, @Owner, @NowUtc, @ErrorCode, @ErrorMessage);
                """, new { delivery.TrackId, State = expectedState, acknowledgement.Edition, acknowledgement.Update,
                    Owner = acknowledgement.Source.ToString(), NowUtc = nowUtc, HistoryId = Guid.NewGuid(),
                    ErrorCode = acknowledgement.Decision == IcEncDecision.Rejected ? "IC_ENC_REJECTED" : null,
                    ErrorMessage = rejectionMessage
                }, transaction, cancellationToken: cancellationToken));
        }

        Guid? applicationJob = null;
        if (acknowledgement.Decision == IcEncDecision.Accepted && delivery.PackageId is Guid packageId &&
            await ReadAcceptedMembersAsync(connection, transaction, packageId, includeYaml: false, cancellationToken) is { } revisions) {
            var (s101, s57) = revisions;
            var work = new AcceptedEncWork(packageId, s101.RevisionId, s57?.RevisionId) { Mode = s101.Mode };
            // Duplicate provider decisions must not silently reset an exhausted application budget.
            applicationJob = await LatestApplicationJobAsync(connection, transaction, work, cancellationToken);
            if (applicationJob is null)
                applicationJob = await jobs.EnqueueWorkflowAsync(connection, transaction, ScheduledJobType.ApplyAcceptedDataset,
                    packageId.ToString("D"), work, cancellationToken, packageId, s101.RevisionId, s57?.RevisionId);
        }
        if (acknowledgement.Decision == IcEncDecision.Accepted && acknowledgement.Specification == ProductSpecification.S102 && delivery.PackageId is null)
            applicationJob = await AcceptedBathymetricPublicationWorkflow.QueueAcceptedAsync(connection, transaction, jobs,
                acknowledgement.DatasetName, delivery.RevisionId, delivery.DeliveryId, cancellationToken);
        return new IcEncAcknowledgementResult(delivery.DeliveryId, delivery.PackageId, applicationJob.HasValue, alreadyRecorded) {
            PackageName = delivery.PackageName,
            ApplicationJobId = applicationJob
        };
    }

    /// <summary>Reads the exact accepted revision identities and their original transport mode.</summary>
    internal static async Task<AcceptedEncWork?> ReadAcceptedWorkAsync(IDbConnection connection, IDbTransaction transaction, Guid packageId, CancellationToken token) {
        var members = await ReadAcceptedMembersAsync(connection, transaction, packageId, includeYaml: false, token);
        return members is { } pair ? new AcceptedEncWork(packageId, pair.S101.RevisionId, pair.S57?.RevisionId) { Mode = pair.S101.Mode } : null;
    }

    /// <summary>Finds the latest application for the exact accepted candidates, including exhausted attempts.</summary>
    internal static Task<Guid?> LatestApplicationJobAsync(IDbConnection connection, IDbTransaction transaction, AcceptedEncWork work, CancellationToken token) =>
        connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT TOP (1) job_id FROM dbo.Job WITH (UPDLOCK, HOLDLOCK)
            WHERE job_type = @Type AND package_id = @PackageId AND revision_id = @S101RevisionId
              AND (related_revision_id = @S57RevisionId OR related_revision_id IS NULL AND @S57RevisionId IS NULL)
            ORDER BY created_at_utc DESC, job_id DESC;
            """, new { Type = ScheduledJobType.ApplyAcceptedDataset, work.PackageId, work.S101RevisionId, work.S57RevisionId }, transaction, cancellationToken: token));

    private static async Task<(PublicationRow S101, PublicationRow? S57)?> ReadAcceptedMembersAsync(IDbConnection connection,
        IDbTransaction transaction, Guid packageId, bool includeYaml, CancellationToken cancellationToken) {
        var package = await connection.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition("""
            SELECT package_id AS Id, source_dataset_name AS SourceDatasetName, s57_dataset_name AS S57DatasetName,
                   s57_discarded AS S57Discarded, s101_discarded AS S101Discarded
            FROM dbo.EncPackage WHERE package_id = @PackageId;
            """, new { PackageId = packageId }, transaction, cancellationToken: cancellationToken));
        if (package is null || package.S57Discarded || package.S101Discarded)
            return null;

        var rows = (await connection.QueryAsync<PublicationRow>(new CommandDefinition("""
            SELECT p.dataset_name AS DatasetName, t.product_specification AS Specification,
                   t.candidate_edition AS Edition, t.candidate_update AS [Update],
                   t.published_edition AS BaseEdition, t.published_update AS BaseUpdate,
                   d.product_revision_id AS RevisionId, CASE WHEN @IncludeYaml = 1 AND t.product_specification = 'S101' THEN r.dataset_yaml END AS DatasetYaml,
                   CONVERT(datetime2(7), j.scan_through_utc) AS SnapshotUtc,
                   COALESCE(TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')), 2) AS Mode
            FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
            JOIN dbo.ProductDelivery d ON d.product_export_track_id = t.product_export_track_id AND d.status = 'Accepted'
            JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id AND r.product_export_track_id = t.product_export_track_id
            JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id
            JOIN dbo.Job j ON j.revision_id = r.product_revision_id AND j.package_id = @PackageId AND j.job_type = 2
            WHERE ((p.dataset_name = @S57 AND t.product_specification = 'S57') OR
                   (p.dataset_name = @S101 AND t.product_specification = 'S101'))
              AND t.state = @Accepted AND t.candidate_edition = r.edition_number AND t.candidate_update = r.update_number
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductRevision newer WHERE newer.product_export_track_id = t.product_export_track_id
                              AND (newer.created_at_utc > r.created_at_utc OR
                                   (newer.created_at_utc = r.created_at_utc AND newer.product_revision_id > r.product_revision_id)));
            """, new { PackageId = packageId, S57 = package.S57DatasetName, S101 = package.SourceDatasetName,
                IncludeYaml = includeYaml, Accepted = ProductState.AcceptedForDistribution }, transaction, cancellationToken: cancellationToken))).ToArray();
        var s101 = rows.SingleOrDefault(row => row.Specification == "S101");
        var s57 = rows.SingleOrDefault(row => row.Specification == "S57");
        return s101 is null || (package.S57DatasetName is null ? s57 is not null : s57 is null) ||
            (s57 is not null && s57.Mode != s101.Mode) ? null : (s101, s57);
    }

    /// <summary>Loads the immutable accepted plan only while its exact revisions remain current.</summary>
    internal static async Task<AcceptedEncPublication?> GetPublicationAsync(IDbConnection connection, IDbTransaction transaction,
        AcceptedEncWork work, CancellationToken cancellationToken) {
        var packageId = work.PackageId;
        var members = await ReadAcceptedMembersAsync(connection, transaction, packageId, includeYaml: true, cancellationToken);
        if (members is null)
            return null;
        var (s101, s57) = members.Value;
        if (s101.RevisionId != work.S101RevisionId || s57?.RevisionId != work.S57RevisionId || s101.Mode != work.Mode)
            return null;
        if (string.IsNullOrWhiteSpace(s101.DatasetYaml))
            throw new InvalidOperationException("The accepted S-101 revision has no immutable source snapshot.");
        var artifacts = (await connection.QueryAsync<PublicationArtifact>(new CommandDefinition("""
            SELECT artifact_kind AS Kind, content AS Content FROM dbo.ProductArtifact
            WHERE product_revision_id = @RevisionId AND artifact_kind IN ('CompilerIndex', 'CatalogueSignature');
            """, new { s101.RevisionId }, transaction, cancellationToken: cancellationToken))).ToArray();
        var index = artifacts.SingleOrDefault(artifact => artifact.Kind == "CompilerIndex")?.Content;
        var signature = artifacts.SingleOrDefault(artifact => artifact.Kind == "CatalogueSignature")?.Content;
        if (index is null || index.Length == 0 || signature is null || signature.Length == 0)
            throw new InvalidOperationException("The accepted S-101 revision has no compiler index or catalogue signature for S-128 publication.");
        return new AcceptedEncPublication(packageId, s57?.DatasetName, s57?.Edition ?? 0, s57?.Update ?? 0,
            s101.DatasetName, s101.Edition, s101.Update, DateTime.SpecifyKind(s101.SnapshotUtc, DateTimeKind.Utc), s101.DatasetYaml, index, signature, s57?.BaseEdition ?? 0, s57?.BaseUpdate ?? 0, s101.BaseEdition, s101.BaseUpdate) {
                Mode = work.Mode,
                ReplayFromUtc = DateTime.SpecifyKind(s57 is not null && s57.SnapshotUtc < s101.SnapshotUtc ? s57.SnapshotUtc : s101.SnapshotUtc, DateTimeKind.Utc),
                S57RevisionId = s57?.RevisionId ?? Guid.Empty,
                S57DetectedAtUtc = s57 is null ? default : DateTime.SpecifyKind(s57.SnapshotUtc, DateTimeKind.Utc),
                S101RevisionId = s101.RevisionId
            };
    }

    /// <summary>Completes an accepted package in the transaction holding the execution lease.</summary>
    internal static async Task CompleteAsync(IDbConnection connection, IDbTransaction transaction, AcceptedEncPublication publication, DateTime nowUtc, CancellationToken cancellationToken) {
        var package = await connection.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition("""
            SELECT package_id AS Id, source_dataset_name AS SourceDatasetName, s57_dataset_name AS S57DatasetName,
                   detected_at_utc AS DetectedAtUtc, s57_discarded AS S57Discarded, s101_discarded AS S101Discarded
            FROM dbo.EncPackage WITH (UPDLOCK, HOLDLOCK) WHERE package_id = @PackageId;
            """, new { publication.PackageId }, transaction, cancellationToken: cancellationToken));
        if (package is null)
            return; // A previous finalization completed after S-128 was written.
        if (package.S57Discarded || package.S101Discarded || package.S57DatasetName != publication.S57DatasetName ||
            package.SourceDatasetName != publication.S101DatasetName)
            throw new InvalidOperationException("The ENC package changed during finalization.");

        foreach (var product in new[] { (DatasetName: publication.S57DatasetName, Specification: "S57", Edition: publication.S57Edition, Update: publication.S57Update,
                                            RevisionId: publication.S57RevisionId, BaseEdition: publication.S57BaseEdition, BaseUpdate: publication.S57BaseUpdate),
                                        (DatasetName: publication.S101DatasetName, Specification: "S101", Edition: publication.S101Edition, Update: publication.S101Update,
                                            RevisionId: publication.S101RevisionId, BaseEdition: publication.S101BaseEdition, BaseUpdate: publication.S101BaseUpdate) }) {
            if (product.DatasetName is null)
                continue;
            var changed = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE t SET state = @Idle, published_edition = @Edition, published_update = @Update,
                    candidate_edition = NULL, candidate_update = NULL, candidate_previous_state = NULL,
                    updated_at_utc = @NowUtc
                FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
                WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification
                  AND t.state = @Accepted AND t.candidate_edition = @Edition AND t.candidate_update = @Update
                  AND t.published_edition = @BaseEdition AND t.published_update = @BaseUpdate
                  AND EXISTS (SELECT 1 FROM dbo.ProductDelivery d JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id AND r.product_export_track_id = t.product_export_track_id
                              WHERE d.product_export_track_id = t.product_export_track_id AND d.status = 'Accepted'
                                AND r.product_revision_id = @RevisionId AND r.edition_number = @Edition AND r.update_number = @Update
                                AND NOT EXISTS (SELECT 1 FROM dbo.ProductRevision newer WITH (UPDLOCK, HOLDLOCK)
                                    WHERE newer.product_export_track_id = t.product_export_track_id
                                      AND (newer.created_at_utc > r.created_at_utc OR
                                           (newer.created_at_utc = r.created_at_utc AND newer.product_revision_id > r.product_revision_id))));
                """, new { product.DatasetName, product.Specification, product.Edition, product.Update,
                    product.RevisionId, product.BaseEdition, product.BaseUpdate, Idle = ProductState.Idle, Accepted = ProductState.AcceptedForDistribution, NowUtc = nowUtc }, transaction, cancellationToken: cancellationToken));
            if (changed != 1)
                throw new InvalidOperationException("An accepted ENC revision changed before SQL finalization.");
            // Dapper can bind DateTime as SQL datetime. Convert before adding a microsecond so
            // SQL completion succeeds and Idle history remains ordered after Published history.
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ProductStateHistory
                    (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
                SELECT @PublishedHistoryId, t.product_export_track_id, @Published, @Edition, @Update, 'IC-ENC acceptance', @NowUtc
                FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
                WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification;
                INSERT INTO dbo.ProductStateHistory
                    (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
                SELECT @IdleHistoryId, t.product_export_track_id, @Idle, @Edition, @Update, 'ENC package finalization', DATEADD(microsecond, 1, CONVERT(datetime2(7), @NowUtc))
                FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
                WHERE p.dataset_name = @DatasetName AND t.product_specification = @Specification;
                """, new { product.DatasetName, product.Specification, product.Edition, product.Update,
                    Published = ProductState.Published, Idle = ProductState.Idle, NowUtc = nowUtc,
                    PublishedHistoryId = Guid.NewGuid(), IdleHistoryId = Guid.NewGuid() }, transaction, cancellationToken: cancellationToken));
        }
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.JobRunState WITH (UPDLOCK, HOLDLOCK)
            SET scan_from_utc = CASE WHEN scan_from_utc < @DetectedAtUtc THEN scan_from_utc ELSE @DetectedAtUtc END
            WHERE source_dataset_name = @SourceDatasetName;
            IF @@ROWCOUNT = 0
                INSERT INTO dbo.JobRunState (source_dataset_name, scan_from_utc) VALUES (@SourceDatasetName, @DetectedAtUtc);
            DELETE FROM dbo.EncPackage WHERE package_id = @PackageId;
            """, new { package.SourceDatasetName, DetectedAtUtc = publication.ReplayFromUtc ?? publication.DetectedAtUtc, publication.PackageId }, transaction, cancellationToken: cancellationToken));
    }

    private sealed class AcknowledgementRow
    {
        public Guid DeliveryId { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? SourceEventId { get; set; }
        public SendToIcEncMode Mode { get; set; }
        public Guid RevisionId { get; set; }
        public Guid TrackId { get; set; }
        public ProductState State { get; set; }
        public int? Edition { get; set; }
        public int? Update { get; set; }
        public int RevisionEdition { get; set; }
        public int RevisionUpdate { get; set; }
        public Guid? PackageId { get; set; }
        /// <summary>Gets or sets the owning S-101 source name, independently of the acknowledged member.</summary>
        public string? PackageName { get; set; }
        public bool S57Discarded { get; set; }
        public bool S101Discarded { get; set; }
    }
    private sealed class PublicationRow
    {
        public SendToIcEncMode Mode { get; set; }
        public int BaseEdition { get; set; }
        public int BaseUpdate { get; set; }
        public DateTime SnapshotUtc { get; set; }
        public string? DatasetYaml { get; set; }
        public string DatasetName { get; set; } = string.Empty;
        public string Specification { get; set; } = string.Empty;
        public int Edition { get; set; }
        public int Update { get; set; }
        public Guid RevisionId { get; set; }
    }
    private sealed class PublicationArtifact
    {
        public string Kind { get; set; } = string.Empty;
        public byte[] Content { get; set; } = [];
    }
}

/// <summary>Freezes the accepted revisions targeted by one authoritative application job.</summary>
internal sealed record AcceptedEncWork(Guid PackageId, Guid S101RevisionId, Guid? S57RevisionId)
{
    /// <summary>Preserves the original delivery mode across restarts and application retries.</summary>
    public SendToIcEncMode Mode { get; init; } = SendToIcEncMode.Live;
}
