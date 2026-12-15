using Dapper;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Options;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Operations;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace ProductCatalogueAPI.Services.BathymetricSurfaces;

/// <summary>Resolves authoritative bathymetric datasets and projects their SQL-owned workflow state.</summary>
/// <param name="productManager">Provides the ArcGIS-backed S-128 catalogue.</param>
/// <param name="connections">Connects to the separate System database.</param>
/// <param name="delivery">Provides the independent bathymetric delivery capability.</param>
/// <param name="registration">Checks exact accepted candidate recovery eligibility.</param>
public sealed class BathymetricSurfaceService(IS128Catalogue productManager, DbConnectionFactory connections, IOptionsMonitor<SendToIcEncOptions> delivery, AcceptedBathymetricPublicationWorkflow? registration = null)
{
    /// <summary>Existing IHO product metadata that identifies bathymetric rows in S-128 and SQL.</summary>
    internal const ProductSpecification Specification = ProductSpecification.S102;

    /// <summary>Loads bathymetric AOIs from the S-128 surface attribute bindings using the existing ArcGIS lane.</summary>
    /// <param name="token">Cancels the SQL projection and waiting for the ArcGIS result.</param>
    /// <returns>AOI geometries and current independent workflow status.</returns>
    public async Task<AOIResponse[]> GetAoisAsync(CancellationToken token) {
        var aois = await productManager.GetDatasetAOIs(Specification.ToString(), token);
        if (aois.Count == 0)
            return [];
        var states = await ReadStatesAsync(null, token);
        return aois.Select(aoi => new AOIResponse {
            Geometry = aoi.Value,
            Attributes = new Attributes {
                DatasetName = aoi.Key,
                ProductSpecification = "S-102",
                BathymetricSurface = Project(aoi.Key, IsCurrentBase(ResolveDataset(aoi.Key), states.GetValueOrDefault(aoi.Key)), states.GetValueOrDefault(aoi.Key)),
                Status = LifecycleStatus(states.GetValueOrDefault(aoi.Key))
            }
        }).ToArray();
    }

    /// <summary>Reads the independent workflow state for one current bathymetric dataset.</summary>
    internal async Task<ExternalProductExportResponse?> GetCurrentAsync(string name, CancellationToken token, ActionPermissions permissions = default) {
        if (ResolveDataset(name) is not { } product)
            return null;
        var states = await ReadStatesAsync(product.DatasetName, token);
        var state = states.GetValueOrDefault(product.DatasetName);
        var currentBase = IsCurrentBase(product, state);
        var response = Project(product.DatasetName, currentBase, state, permissions with { PublishBathymetry = permissions.PublishBathymetry && currentBase });
        if (permissions.Manage && state is { HasActiveWork: false, ActiveJobId: null, Held: false }) {
            if (currentBase && product.PublishedEdition < int.MaxValue &&
                (state.State is null or ProductState.Idle or ProductState.Error or ProductState.ChangesDetected) &&
                (state.HasPendingObservation || product.PublishedEdition == 0 && state.HasBaseline))
                response = response with { AvailableActions = [.. response.AvailableActions, ProductAction.Export] };
            if (state.State == ProductState.AcceptedForDistribution && registration is not null &&
                await registration.CatalogueAsync(product.DatasetName, enqueue: false, token, response.ActionSnapshot ?? "") is not null)
                response = response with { AvailableActions = [.. response.AvailableActions, ProductAction.CatalogueDataset] };
        }
        return response;
    }

    /// <summary>Loads the latest independent candidate, delivery and active producer work in a single query.</summary>
    private async Task<Dictionary<string, SurfaceState>> ReadStatesAsync(string? name, CancellationToken token) {
        using var db = connections.Create();
        var rows = await db.QueryAsync<SurfaceState>(new CommandDefinition($$"""
            WITH names AS (
                SELECT p.dataset_name FROM dbo.Product p JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id
                WHERE t.product_specification = 'S102' AND (@Name IS NULL OR p.dataset_name = @Name)
                UNION
                SELECT CONVERT(nvarchar(64), work_key) FROM dbo.Job
                WHERE job_type = @Export AND finished_at_utc IS NULL AND (@Name IS NULL OR work_key = @Name)
                UNION SELECT CONVERT(nvarchar(64), SUBSTRING(job_name, LEN(@PendingPrefix) + 1, 64)) FROM dbo.JobRunState
                WHERE job_name LIKE @PendingPrefix + '%' AND (@Name IS NULL OR job_name = @PendingPrefix + @Name)
                UNION SELECT CONVERT(nvarchar(64), @Name) WHERE @Name IS NOT NULL
            )
            SELECT n.dataset_name AS DatasetName, r.product_revision_id AS RevisionId, t.candidate_edition AS Edition,
                t.published_edition AS PublishedEdition, t.published_update AS PublishedUpdate,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.JobRunState p0 WHERE p0.job_name = @PendingPrefix + n.dataset_name) THEN 1 ELSE 0 END) AS HasPendingObservation,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.JobRunState p0 WHERE p0.job_name = @Checkpoint) THEN 1 ELSE 0 END) AS HasBaseline,
                CONVERT(bit, CASE WHEN {{ProductRepository.VerifiedBathymetricValidationPredicate("r.product_revision_id")}} THEN 1 ELSE 0 END) AS HasVerifiedBathymetricValidation,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.Job leaseJob JOIN dbo.ProductRevision lr ON lr.product_revision_id = leaseJob.revision_id
                    WHERE lr.product_export_track_id = t.product_export_track_id AND leaseJob.job_type IN (2,3) AND leaseJob.state = 1
                      AND leaseJob.lease_expires_at_utc > TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')) THEN 1 ELSE 0 END) AS HasLiveExecutionLease,
                t.state AS State, t.product_export_track_id AS TrackId, t.candidate_update AS CandidateUpdate, t.candidate_previous_state AS PreviousState,
                CONVERT(bit, CASE WHEN {{ProductRepository.ActiveWorkPredicate()}} THEN 1 ELSE 0 END) AS HasActiveWork,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductDelivery d1 WHERE d1.product_revision_id = r.product_revision_id AND d1.status <> 'NotDelivered') THEN 1 ELSE 0 END) AS HasProtectedDelivery,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductDelivery d1 WHERE d1.product_revision_id = r.product_revision_id AND d1.status <> 'NotDelivered' AND NOT (d1.status = 'Rejected' AND t.state = 7)) THEN 1 ELSE 0 END) AS HasProtectedDiscardDelivery,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductArtifact a1 WHERE a1.product_revision_id = r.product_revision_id AND a1.artifact_kind = 'ExchangeSet') THEN 1 ELSE 0 END) AS HasExchangeSet,
                COALESCE(t.updated_at_utc, CONVERT(datetime2(7), j.created_at_utc)) AS UpdatedAtUtc,
                a.product_artifact_id AS ValidationArtifactId, d.delivery_id AS DeliveryId, d.status AS DeliveryStatus,
                TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')) AS DeliveryMode,
                j.job_id AS ActiveJobId, j.state AS JobState,
                CONVERT(bit, CASE WHEN lastExport.state IN (3,4,5) THEN 1 ELSE 0 END) AS ProducerFailed,
                CONVERT(bit, CASE WHEN lastRegistration.state IN (2,3,4,5) OR lastRegistration.job_id IS NULL THEN 1 ELSE 0 END) AS RegistrationFailed,
                CONVERT(bit, CASE WHEN h.product_export_track_id IS NULL THEN 0 ELSE 1 END) AS Held
            FROM names n
            LEFT JOIN dbo.Product p ON p.dataset_name = n.dataset_name
            LEFT JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id AND t.product_specification = 'S102'
            LEFT JOIN dbo.ProductExportTrackFreezeHold h ON h.product_export_track_id = t.product_export_track_id
            LEFT JOIN dbo.Job j ON j.work_key = n.dataset_name AND j.job_type = @Export AND j.finished_at_utc IS NULL
            OUTER APPLY (SELECT TOP 1 product_revision_id FROM dbo.ProductRevision r0
                WHERE r0.product_export_track_id = t.product_export_track_id AND r0.edition_number = t.candidate_edition AND r0.update_number = t.candidate_update
                ORDER BY r0.created_at_utc DESC, r0.product_revision_id DESC) r
            OUTER APPLY (SELECT TOP 1 product_artifact_id FROM dbo.ProductArtifact a0
                WHERE a0.product_revision_id = r.product_revision_id AND a0.artifact_kind = 'ValidationReport'
                ORDER BY a0.created_at_utc DESC, a0.product_artifact_id DESC) a
            OUTER APPLY (SELECT TOP 1 * FROM dbo.ProductDelivery d0
                WHERE d0.product_revision_id = r.product_revision_id
                ORDER BY d0.reserved_at_utc DESC, d0.delivery_id DESC) d
            LEFT JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id
            OUTER APPLY (SELECT TOP 1 state FROM dbo.Job e WHERE e.job_type = @Export AND e.work_key = n.dataset_name
                ORDER BY e.created_at_utc DESC, e.job_id DESC) lastExport
            OUTER APPLY (SELECT TOP 1 job_id, state FROM dbo.Job a WHERE a.job_type = 6 AND a.package_id IS NULL AND a.revision_id = r.product_revision_id
                ORDER BY a.created_at_utc DESC, a.job_id DESC) lastRegistration;
            """, new { Name = name, Export = (int)ScheduledJobType.ExportBathymetricSurface, PendingPrefix = ScheduledBathymetricWorkflow.PendingPrefix, Checkpoint = ScheduledBathymetricWorkflow.Checkpoint }, cancellationToken: token));
        return rows.ToDictionary(row => row.DatasetName, StringComparer.OrdinalIgnoreCase);
    }

    private bool IsCurrentBase((string DatasetName, int PublishedEdition, bool HasPublishedVersion)? product, SurfaceState? state) =>
        productManager.IsAvailable && product is { HasPublishedVersion: true } current &&
        (state?.TrackId is null || state.PublishedEdition == current.PublishedEdition && state.PublishedUpdate == 0);

    private static ProductStatus LifecycleStatus(SurfaceState? state) => state switch {
        { ActiveJobId: not null, State: null or ProductState.Idle or ProductState.ChangesDetected } => ProductStatus.Exporting,
        { State: ProductState.ChangesDetected, ProducerFailed: true } => ProductStatus.Error,
        { HasPendingObservation: true, State: null or ProductState.Idle } => ProductStatus.ChangesDetected,
        _ => (ProductStatus)(state?.State ?? ProductState.Idle)
    };

    /// <summary>Maps producer, validation and delivery state onto the independent map layer.</summary>
    private ExternalProductExportResponse Project(string name, bool hasPublishedVersion, SurfaceState? state, ActionPermissions permissions = default) {
        var status = state switch {
            { DeliveryStatus: "Sending" } => ExternalProductExportStatus.Sending,
            { DeliveryStatus: "Uncertain" } => ExternalProductExportStatus.DeliveryNeedsReview,
            { State: ProductState.AcceptedForDistribution, RegistrationFailed: true } => ExternalProductExportStatus.RegistrationFailed,
            { State: ProductState.AcceptedForDistribution } => ExternalProductExportStatus.AcceptedForDistribution,
            { State: ProductState.InTransit } => ExternalProductExportStatus.Submitted,
            { Held: true } or { State: ProductState.Frozen } => ExternalProductExportStatus.Hold,
            { State: ProductState.Validating } => ExternalProductExportStatus.Validating,
            { State: ProductState.Exported } => ExternalProductExportStatus.Exported,
            { State: ProductState.Exporting } or { JobState: ScheduledJobState.Running } => ExternalProductExportStatus.Exporting,
            { State: ProductState.ChangesDetected, ActiveJobId: not null } => ExternalProductExportStatus.Exporting,
            { State: ProductState.ChangesDetected, ProducerFailed: true } => ExternalProductExportStatus.Error,
            { State: ProductState.ChangesDetected } => ExternalProductExportStatus.ChangesDetected,
            { State: ProductState.ReadyForDistribution } ready when !hasPublishedVersion || !ready.HasVerifiedBathymetricValidation => ExternalProductExportStatus.ValidationNeedsReview,
            { State: ProductState.ReadyForDistribution } => ExternalProductExportStatus.ReadyForDistribution,
            { State: ProductState.Error or ProductState.Rejected } => ExternalProductExportStatus.Error,
            { ActiveJobId: not null } => ExternalProductExportStatus.Exporting,
            { HasPendingObservation: true } => ExternalProductExportStatus.ChangesDetected,
            _ => ExternalProductExportStatus.Idle
        };
        return new(name, state?.RevisionId ?? state?.ActiveJobId, state?.Edition, status,
            state?.UpdatedAtUtc is DateTime updated ? DateTime.SpecifyKind(updated, DateTimeKind.Utc) : null,
            state?.ValidationArtifactId, state?.DeliveryId, state?.DeliveryMode) {
            Lifecycle = LifecycleStatus(state).ToString(), ActionSnapshot = ActionSnapshot.Dataset(state?.RevisionId),
            HasPendingObservation = state?.HasPendingObservation == true, Held = state?.Held == true, DeliveryStatus = state?.DeliveryStatus,
            AvailableActions = state?.HasActiveWork == true || state?.ActiveJobId is not null ? [] :
                ProductActionService.DatasetActions(Specification, state is { TrackId: not null, State: not null } ? new ProductExportTrackRecord {
                    Id = state.TrackId.Value, DatasetName = name, ProductSpecification = Specification, State = state.State.Value,
                    CandidateEdition = state.Edition, CandidateUpdate = state.CandidateUpdate, CandidatePreviousState = state.PreviousState,
                    HasLiveExecutionLease = state.HasLiveExecutionLease, IsManuallyFrozen = state.Held, HasActiveWork = state.HasActiveWork, LatestRevisionId = state.RevisionId, HasExchangeSet = state.HasExchangeSet, HasVerifiedBathymetricValidation = state.HasVerifiedBathymetricValidation,
                    HasProtectedDelivery = state.HasProtectedDelivery, HasProtectedDiscardDelivery = state.HasProtectedDiscardDelivery
                } : null, false, false, permissions, hasPublishedVersion)
        };
    }

    private sealed class SurfaceState
    {
        public string DatasetName { get; set; } = string.Empty;
        public Guid? RevisionId { get; set; }
        public int? Edition { get; set; }
        public ProductState? State { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public Guid? ValidationArtifactId { get; set; }
        public Guid? DeliveryId { get; set; }
        public string? DeliveryStatus { get; set; }
        public SendToIcEncMode? DeliveryMode { get; set; }
        public Guid? ActiveJobId { get; set; }
        public ScheduledJobState? JobState { get; set; }
        public bool Held { get; set; }
        public bool ProducerFailed { get; set; }
        public bool RegistrationFailed { get; set; }
        public Guid? TrackId { get; set; }
        public int? CandidateUpdate { get; set; }
        public ProductState? PreviousState { get; set; }
        public bool HasLiveExecutionLease { get; set; }
        public bool HasActiveWork { get; set; }
        public bool HasProtectedDelivery { get; set; }
        public bool HasProtectedDiscardDelivery { get; set; }
        public bool HasExchangeSet { get; set; }
        public bool HasVerifiedBathymetricValidation { get; set; }
        public bool HasPendingObservation { get; set; }
        public bool HasBaseline { get; set; }
        public int? PublishedEdition { get; set; }
        public int? PublishedUpdate { get; set; }
    }

    /// <summary>Resolves the canonical name of a dataset currently classified as a bathymetric surface.</summary>
    /// <param name="name">Caller-supplied dataset name.</param>
    /// <returns>The canonical name and published edition, or null when no usable bathymetric dataset matches.</returns>
    internal (string DatasetName, int PublishedEdition, bool HasPublishedVersion)? ResolveDataset(string name) {
        var product = productManager.ElectronicProduct(name, Specification.ToString());
        if (product?.datasetName is not string catalogueName)
            return null;

        var datasetName = catalogueName.Trim();
        return IsDatasetName(datasetName) ? (datasetName, product.editionNumber ?? 0, HasPublishedVersion(product.editionNumber, product.updateNumber)) : null;
    }

    internal static bool HasPublishedVersion(int? edition, int? update) => edition is >= 0 && update == 0;

    /// <summary>Checks that a dataset name can be used in an API route and FTP directory.</summary>
    /// <param name="name">Name to check.</param>
    /// <returns>Whether the name meets the SQL size and permitted character constraints.</returns>
    internal static bool IsDatasetName(string? name) =>
        name is { Length: >= 1 and <= 64 } && DatasetStem(name) is { Length: > 0 } stem
        && stem.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    /// <summary>Normalizes a catalogue name to the HDF5 filename stem.</summary>
    /// <param name="name">Catalogue dataset name with or without the HDF5 extension.</param>
    /// <returns>The filename stem used for exchange-set validation.</returns>
    internal static string DatasetStem(string name) => name.EndsWith(".h5", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
}
