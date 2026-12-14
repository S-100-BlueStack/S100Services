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
public sealed class BathymetricSurfaceService(IS128Catalogue productManager, DbConnectionFactory connections, IOptionsMonitor<SendToIcEncOptions> delivery)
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
                BathymetricSurface = Project(aoi.Key, ResolveDataset(aoi.Key)?.PublishedEdition, states.GetValueOrDefault(aoi.Key))
            }
        }).ToArray();
    }

    /// <summary>Reads the independent workflow state for one current bathymetric dataset.</summary>
    internal async Task<ExternalProductExportResponse?> GetCurrentAsync(string name, CancellationToken token, ActionPermissions permissions = default) {
        if (ResolveDataset(name) is not { } product)
            return null;
        var states = await ReadStatesAsync(product.DatasetName, token);
        return Project(product.DatasetName, product.PublishedEdition, states.GetValueOrDefault(product.DatasetName), permissions);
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
            )
            SELECT n.dataset_name AS DatasetName, r.product_revision_id AS RevisionId, t.candidate_edition AS Edition,
                t.state AS State, t.product_export_track_id AS TrackId, t.candidate_update AS CandidateUpdate, t.candidate_previous_state AS PreviousState,
                CONVERT(bit, CASE WHEN {{ProductRepository.ActiveWorkPredicate()}} THEN 1 ELSE 0 END) AS HasActiveWork,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductDelivery d1 WHERE d1.product_revision_id = r.product_revision_id AND d1.status <> 'NotDelivered') THEN 1 ELSE 0 END) AS HasProtectedDelivery,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductDelivery d1 WHERE d1.product_revision_id = r.product_revision_id AND d1.status <> 'NotDelivered' AND NOT (d1.status = 'Rejected' AND t.state = 7)) THEN 1 ELSE 0 END) AS HasProtectedDiscardDelivery,
                CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductArtifact a1 WHERE a1.product_revision_id = r.product_revision_id AND a1.artifact_kind = 'ExchangeSet') THEN 1 ELSE 0 END) AS HasExchangeSet,
                COALESCE(t.updated_at_utc, CONVERT(datetime2(7), j.created_at_utc)) AS UpdatedAtUtc,
                a.product_artifact_id AS ValidationArtifactId, d.delivery_id AS DeliveryId, d.status AS DeliveryStatus,
                TRY_CONVERT(int, JSON_VALUE(deliveryJob.payload, '$.Mode')) AS DeliveryMode,
                j.job_id AS ActiveJobId, j.state AS JobState,
                CONVERT(bit, CASE WHEN h.product_export_track_id IS NULL THEN 0 ELSE 1 END) AS Held
            FROM names n
            LEFT JOIN dbo.Product p ON p.dataset_name = n.dataset_name
            LEFT JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id AND t.product_specification = 'S102'
            LEFT JOIN dbo.ProductExportTrackFreezeHold h ON h.product_export_track_id = t.product_export_track_id
            LEFT JOIN dbo.Job j ON j.work_key = n.dataset_name AND j.job_type = @Export AND j.finished_at_utc IS NULL
            OUTER APPLY (SELECT TOP 1 product_revision_id FROM dbo.ProductRevision r0
                WHERE r0.product_export_track_id = t.product_export_track_id AND r0.edition_number = t.candidate_edition
                ORDER BY r0.created_at_utc DESC, r0.product_revision_id DESC) r
            OUTER APPLY (SELECT TOP 1 product_artifact_id FROM dbo.ProductArtifact a0
                WHERE a0.product_revision_id = r.product_revision_id AND a0.artifact_kind = 'ValidationReport'
                ORDER BY a0.created_at_utc DESC, a0.product_artifact_id DESC) a
            OUTER APPLY (SELECT TOP 1 * FROM dbo.ProductDelivery d0
                WHERE d0.product_revision_id = r.product_revision_id AND d0.status <> 'NotDelivered'
                ORDER BY d0.reserved_at_utc DESC, d0.delivery_id DESC) d
            LEFT JOIN dbo.Job deliveryJob ON deliveryJob.job_id = d.job_id;
            """, new { Name = name, Export = (int)ScheduledJobType.ExportBathymetricSurface }, cancellationToken: token));
        return rows.ToDictionary(row => row.DatasetName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Maps producer, validation and delivery state onto the independent map layer.</summary>
    private ExternalProductExportResponse Project(string name, int? publishedEdition, SurfaceState? state, ActionPermissions permissions = default) {
        var status = state switch {
            { DeliveryStatus: "Sending" } => ExternalProductExportStatus.Sending,
            { DeliveryStatus: "Uncertain" } => ExternalProductExportStatus.DeliveryNeedsReview,
            { State: ProductState.AcceptedForDistribution, Edition: var edition } when edition <= publishedEdition => ExternalProductExportStatus.Idle,
            { State: ProductState.AcceptedForDistribution } => ExternalProductExportStatus.Submitted,
            { State: ProductState.InTransit } => ExternalProductExportStatus.Submitted,
            { Held: true } or { State: ProductState.Frozen } => ExternalProductExportStatus.Hold,
            { JobState: ScheduledJobState.Running } => ExternalProductExportStatus.Exporting,
            { State: ProductState.ChangesDetected } => ExternalProductExportStatus.ChangesDetected,
            { State: ProductState.ReadyForDistribution } => ExternalProductExportStatus.ReadyForDistribution,
            { State: ProductState.Error or ProductState.Rejected } => ExternalProductExportStatus.Error,
            { ActiveJobId: not null } => ExternalProductExportStatus.Exporting,
            _ => ExternalProductExportStatus.Idle
        };
        return new(name, state?.RevisionId ?? state?.ActiveJobId, state?.Edition, status,
            state?.UpdatedAtUtc is DateTime updated ? DateTime.SpecifyKind(updated, DateTimeKind.Utc) : null,
            state?.ValidationArtifactId, state?.DeliveryId, state?.DeliveryMode) {
            AvailableActions = state?.HasActiveWork == true || state?.ActiveJobId is not null ? [] :
                ProductActionService.DatasetActions(Specification, state is { TrackId: not null, State: not null } ? new ProductExportTrackRecord {
                    Id = state.TrackId.Value, DatasetName = name, ProductSpecification = Specification, State = state.State.Value,
                    CandidateEdition = state.Edition, CandidateUpdate = state.CandidateUpdate, CandidatePreviousState = state.PreviousState,
                    IsManuallyFrozen = state.Held, HasActiveWork = state.HasActiveWork, HasBlockingHoldWork = state.HasActiveWork, LatestRevisionId = state.RevisionId, HasExchangeSet = state.HasExchangeSet,
                    HasProtectedDelivery = state.HasProtectedDelivery, HasProtectedDiscardDelivery = state.HasProtectedDiscardDelivery
                } : null, false, false, false, permissions, publishedEdition.HasValue)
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
        public Guid? TrackId { get; set; }
        public int? CandidateUpdate { get; set; }
        public ProductState? PreviousState { get; set; }
        public bool HasActiveWork { get; set; }
        public bool HasProtectedDelivery { get; set; }
        public bool HasProtectedDiscardDelivery { get; set; }
        public bool HasExchangeSet { get; set; }
    }

    /// <summary>Resolves the canonical name of a dataset currently classified as a bathymetric surface.</summary>
    /// <param name="name">Caller-supplied dataset name.</param>
    /// <returns>The canonical name and published edition, or null when no usable bathymetric dataset matches.</returns>
    internal (string DatasetName, int PublishedEdition)? ResolveDataset(string name) {
        var product = productManager.ElectronicProduct(name, Specification.ToString());
        if (product?.datasetName is not string catalogueName)
            return null;

        var datasetName = catalogueName.Trim();
        return IsDatasetName(datasetName) ? (datasetName, product.editionNumber ?? 0) : null;
    }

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
