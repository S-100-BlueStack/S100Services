using ProductCatalogueAPI.Models;
using ProductCatalogue.Contracts;
using System.Text.Json.Serialization;

namespace ProductCatalogueAPI.Contracts
{
    public static class ResponseTypes
    {
        public class ApiResponse
        {
            public bool Success { get; set; } = true;
            public string? Message { get; set; }
            public int? TotalHits { get; set; }
            public double? DurationMs { get; set; }
            public DateTime Timestamp { get; private set; } = DateTime.UtcNow;
        }

        public class ApiResponse<T> : ApiResponse
        {
            public T? Data { get; set; }
        }

        public class AOIResponse
        {
            public required string Geometry { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public required Attributes? Attributes { get; set; }
        }

        public class Attributes
        {
            /// <summary>Gets the ENC package represented by this S-101 AOI.</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public EncPackageResponse? Package { get; set; }
            /// <summary>Current authorized actions on the exact ENC package, when requested through status.</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public PackageControlResponse? PackageControl { get; set; }
            /// <summary>Commands on the root package or standalone dataset; nested member commands have independent scope.</summary>
            public ProductAction[] AvailableActions { get; set; } = [];
            /// <summary>Echo in X-Action-Snapshot when publishing, discarding, validating or cataloguing this candidate.</summary>
            public string? ActionSnapshot { get; set; }
            /// <summary>Gets the independent workflow of a bathymetric AOI.</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public ExternalProductExportResponse? BathymetricSurface { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DatasetName { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? ProductSpecification { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? DisplayScale { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? UsageBand { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? Edition { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? Update { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public DateOnly? IssueDate { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public ProductStatus? Status { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? ErrorMessage { get; set; }
        }

        /// <summary>One product or ENC package with each current member and candidate represented once.</summary>
        public sealed class ProductResponse
        {
            /// <summary>Canonical source dataset name, or the standalone dataset name.</summary>
            public required string Name { get; init; }
            /// <summary>Aggregate package status, or the standalone workflow status.</summary>
            public ProductStatus? Status { get; init; }
            /// <summary>Public diagnostic explaining an aggregate failure, if any.</summary>
            public string? ErrorMessage { get; init; }
            /// <summary>Catalogue usage band for the source.</summary>
            public int? UsageBand { get; init; }
            /// <summary>Catalogue optimum display scale for the source.</summary>
            public int? DisplayScale { get; init; }
            /// <summary>Current package identity, if one exists; required only for exact rejection acknowledgement.</summary>
            public Guid? PackageId { get; init; }
            /// <summary>UTC cutoff of the current source snapshot.</summary>
            public DateTime? DetectedAtUtc { get; init; }
            /// <summary>UTC construction time of the current source snapshot.</summary>
            public DateTime? BuiltAtUtc { get; init; }
            /// <summary>Independently versioned members, with current candidate artifacts attached to their owner.</summary>
            public required IReadOnlyList<ProductDetailMemberResponse> Members { get; init; }
            /// <summary>Commands scoped to the root resource.</summary>
            public ProductAction[] AvailableActions { get; set; } = [];
            /// <summary>Echo in X-Action-Snapshot when publishing, discarding, validating or cataloguing this candidate.</summary>
            public string? ActionSnapshot { get; set; }
            /// <summary>Package mutation preconditions, independent of permissions.</summary>
            public PackageControlResponse? PackageControl { get; set; }
        }

        /// <summary>Published catalogue version and independent current workflow state for one dataset.</summary>
        /// <param name="DatasetName">Canonical member name.</param>
        /// <param name="ProductSpecification">Normalized catalogue specification identifier.</param>
        /// <param name="CurrentEdition">Edition in the S-128 catalogue.</param>
        /// <param name="CurrentUpdate">Update in the S-128 catalogue.</param>
        /// <param name="IssueDate">Published issue date.</param>
        /// <param name="CandidateEdition">Reserved candidate edition, or null when no candidate exists.</param>
        /// <param name="CandidateUpdate">Reserved candidate update, or null when no candidate exists.</param>
        /// <param name="Status">Current member workflow state, independent of the aggregate package.</param>
        /// <param name="Held">Whether an operator hold prevents execution.</param>
        /// <param name="Discarded">Whether this package member was discarded.</param>
        /// <param name="ErrorMessage">Public member diagnostic.</param>
        /// <param name="UpdatedAtUtc">Last member workflow transition.</param>
        /// <param name="ValidationArtifacts">Links belonging only to the current candidate revision.</param>
        public sealed record ProductDetailMemberResponse(string DatasetName, string ProductSpecification, int? CurrentEdition, int? CurrentUpdate,
            DateOnly? IssueDate, int? CandidateEdition, int? CandidateUpdate, ProductCatalogueAPI.Data.Models.ProductState Status, bool Held,
            bool Discarded, string? ErrorMessage, DateTime? UpdatedAtUtc, IReadOnlyList<ProductArtifactLinkResponse> ValidationArtifacts) {
            /// <summary>Commands scoped to this member dataset.</summary>
            public ProductAction[] AvailableActions { get; init; } = [];
            /// <summary>Echo in X-Action-Snapshot when publishing, discarding, validating or cataloguing this candidate.</summary>
            public string? ActionSnapshot { get; init; }
            /// <summary>Latest catalogue attempt on this accepted revision.</summary>
            public ScheduledJobState? CatalogueJobState { get; init; }
            /// <summary>Mode of the confirmed handoff.</summary>
            public SendToIcEncMode? DeliveryMode { get; init; }
        }

        public class ProductHistoryResponse
        {
            public Guid Id { get; set; }
            public required string Name { get; set; }
            public required string ProductSpecification { get; set; }
            public int? Edition { get; set; }
            public int? Update { get; set; }
            public required ProductStatus Status { get; set; }
            public required DateTime From { get; set; }
            public required DateTime To { get; set; }
            public string? Owner { get; set; }
            public string? ErrorCode { get; set; }
            public string? ErrorMessage { get; set; }
            /// <summary>Indicates whether the track currently has a manual freeze hold.</summary>
            public bool IsManuallyFrozen { get; set; }
        }

        public class DashboardResponse
        {
            public DateTimeOffset GeneratedAt { get; set; }
            public DashboardRangeResponse Range { get; set; } = new();
            public DashboardSummaryResponse Summary { get; set; } = new();
            public List<DashboardStatusSummaryItemResponse> StatusSummary { get; set; } = [];
            public List<DashboardOperationSummaryItemResponse> OperationSummary { get; set; } = [];
            public DashboardPagingResponse Paging { get; set; } = new();
            public DashboardFilterOptionsResponse FilterOptions { get; set; } = new();
            public List<DashboardActivityResponse> Activities { get; set; } = [];
            /// <summary>Live and simulated delivery outcomes counted from immutable revision deliveries.</summary>
            public DashboardDistributionSummaryResponse? Distribution { get; set; }
            /// <summary>Current track state, independent of the selected historical range.</summary>
            public DashboardOperationalHealthResponse? OperationalHealth { get; set; }
            /// <summary>Stored report files created within the selected UTC interval.</summary>
            public DashboardReportSummaryResponse? ReportSummary { get; set; }
            /// <summary>Exact Product, specification and revision ownership for available report files.</summary>
            public List<DashboardReportArtifactResponse> ReportArtifacts { get; set; } = [];
            /// <summary>Daily counts from the complete filtered activity set, never just the current page.</summary>
            public List<DashboardActivityTrendResponse> ActivityTrend { get; set; } = [];
            /// <summary>Daily live delivery outcomes, scoped to the reporting interval and product.</summary>
            public List<DashboardDistributionTrendResponse> DistributionTrend { get; set; } = [];
            public List<DashboardProductBreakdownResponse> ProductBreakdown { get; set; } = [];
        }

        public class DashboardDistributionSummaryResponse
        {
            public DashboardDistributionCountsResponse Live { get; set; } = new();
            public List<DashboardDistributionBreakdownResponse> BySpecification { get; set; } = [];
        }

        public class DashboardDistributionCountsResponse
        {
            public int Sent { get; set; }
            public int Accepted { get; set; }
            public int Rejected { get; set; }
            /// <summary>Delivered in the reporting interval and still awaiting a decision.</summary>
            public int Pending { get; set; }
            public int Uncertain { get; set; }
            public decimal? AcceptanceRatePercent { get; set; }
        }

        public class DashboardDistributionBreakdownResponse
        {
            public required string ProductSpecification { get; set; }
            public DashboardDistributionCountsResponse Counts { get; set; } = new();
        }

        public class DashboardOperationalHealthResponse
        {
            public DateTimeOffset AsOfUtc { get; set; }
            public int Tracks { get; set; }
            public int OpenErrors { get; set; }
            public int Processing { get; set; }
            public int AwaitingIcEnc { get; set; }
            /// <summary>Distinct accepted export tracks awaiting catalogue completion, including recovery.</summary>
            public int AwaitingCatalogue { get; set; }
            /// <summary>Distinct export tracks held directly or by their package.</summary>
            public int Paused { get; set; }
        }

        public class DashboardReportSummaryResponse
        {
            public int Total { get; set; }
            public int IcEnc { get; set; }
            public int InternalValidation { get; set; }
            public int ValidationDiagnostics { get; set; }
        }

        public class DashboardReportArtifactResponse
        {
            public Guid Id { get; set; }
            public Guid? RevisionId { get; set; }
            public required string DatasetName { get; set; }
            public required string ProductSpecification { get; set; }
            public required string Kind { get; set; }
            public required string FileName { get; set; }
            public DateTimeOffset CreatedAtUtc { get; set; }
            public required string Url { get; set; }
        }

        public class DashboardActivityTrendResponse
        {
            public required string Day { get; set; }
            public int Activities { get; set; }
            public int Failed { get; set; }
            public int Important { get; set; }
        }

        public class DashboardDistributionTrendResponse
        {
            public required string Day { get; set; }
            public int Sent { get; set; }
            public int Accepted { get; set; }
            public int Rejected { get; set; }
        }

        public class DashboardProductBreakdownResponse
        {
            public required string ProductSpecification { get; set; }
            public int Activities { get; set; }
            public int ProductsTouched { get; set; }
            public int Failed { get; set; }
        }

        public class DashboardPagingResponse
        {
            public int? PageSize { get; set; }
            public int Returned { get; set; }
            public int Total { get; set; }
            public bool HasMore { get; set; }
            public string? NextCursor { get; set; }
        }

        public class DashboardFilterOptionsResponse
        {
            public List<DashboardFilterOptionResponse> Types { get; set; } = [];
            public List<DashboardFilterOptionResponse> Statuses { get; set; } = [];
            public List<DashboardFilterOptionResponse> Products { get; set; } = [];
        }

        public class DashboardFilterOptionResponse
        {
            public required string Value { get; set; }
            public required string Label { get; set; }
        }

        public class DashboardRangeResponse
        {
            public DateTimeOffset From { get; set; }
            public DateTimeOffset To { get; set; }
            public string TimeZone { get; set; } = "Europe/Copenhagen";
        }

        public class DashboardSummaryResponse
        {
            public int TotalActivities { get; set; }
            public int ProductsTouched { get; set; }
            public int ImportantChanges { get; set; }
            public int FailedOperations { get; set; }
            public int ReportsAvailable { get; set; }
        }

        public class DashboardStatusSummaryItemResponse
        {
            public required string Status { get; set; }
            public int Count { get; set; }
        }

        public class DashboardOperationSummaryItemResponse
        {
            public required string Type { get; set; }
            public int Count { get; set; }
            public int Failed { get; set; }
        }

        public class DashboardActivityResponse
        {
            public required string Id { get; set; }
            public DateTimeOffset Timestamp { get; set; }
            public required string DatasetName { get; set; }
            public required string ProductName { get; set; }
            public string? ProductSpecification { get; set; }
            public required string Type { get; set; }
            public required string Severity { get; set; }
            public required string Title { get; set; }
            public string? Description { get; set; }
            public required string Status { get; set; }
            public string? Actor { get; set; }
            public int? Edition { get; set; }
            public int? Update { get; set; }
            public DashboardActivityLinksResponse Links { get; set; } = new();
            public List<DashboardActivityDetailResponse> Details { get; set; } = [];
        }

        public class DashboardActivityLinksResponse
        {
            public bool Review { get; set; }
            public bool Analyze { get; set; }
            public bool History { get; set; }
            public List<DashboardReportLinkResponse> IcEncReports { get; set; } = [];
            public List<DashboardReportLinkResponse> InternalValidationReports { get; set; } = [];
        }

        public class DashboardReportLinkResponse
        {
            public required string Id { get; set; }
            public string? Title { get; set; }
            public string? Status { get; set; }
            public DateTimeOffset? GeneratedAt { get; set; }
            public string? Url { get; set; }
        }

        public class DashboardActivityDetailResponse
        {
            public required string Label { get; set; }
            public required string Value { get; set; }
        }

        public sealed record ProductArtifactLinkResponse(Guid Id, string FileName, string MediaType, DateTime CreatedAtUtc, string Url);

        public sealed record ProductArtifactHistoryResponse(
            Guid Id,
            Guid TrackId,
            Guid? RevisionId,
            string DatasetName,
            string ProductSpecification,
            string Kind,
            string FileName,
            string MediaType,
            DateTime CreatedAtUtc,
            string Url);

        public sealed record ProductWorkspaceFreshnessResponse(
            string DatasetName,
            string? Revision,
            bool Available);

        public enum ProductStatus : int
        {
            Idle = 1, // Default. No changes detected.
            Exported = 2, // Exported as new edition/update.
            Frozen = 5, // Frozen and awaits manual action.
            InTransit = 6, // Awaiting IC-ENC confirmation.
            Rejected = 7, // Rejected by IC-ENC.
            ChangesDetected = 8,
            Exporting = 9,
            Validating = 10,
            ReadyForDistribution = 11,
            AcceptedForDistribution = 12,
            Published = 13,
            Cancelled = 14,
            Error = 15
        }
    }
}
