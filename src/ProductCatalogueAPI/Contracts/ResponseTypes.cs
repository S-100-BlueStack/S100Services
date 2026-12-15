namespace ProductCatalogueAPI.Contracts
{
    public static class ResponseTypes
    {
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
            /// <summary>Live delivery outcomes counted from immutable candidate deliveries.</summary>
            public DashboardDistributionSummaryResponse? Distribution { get; set; }
            /// <summary>Current product state, independent of the selected historical range.</summary>
            public DashboardOperationalHealthResponse? OperationalHealth { get; set; }
            /// <summary>Stored report files created within the selected UTC interval.</summary>
            public DashboardReportSummaryResponse? ReportSummary { get; set; }
            /// <summary>Exact Product, specification and candidate ownership for available report files.</summary>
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
            public int Products { get; set; }
            public int OpenErrors { get; set; }
            public int Processing { get; set; }
            public int AwaitingIcEnc { get; set; }
            /// <summary>Distinct accepted export products awaiting catalogue completion, including recovery.</summary>
            public int AwaitingCatalogue { get; set; }
            /// <summary>Distinct export products held directly or by their package.</summary>
            public int Held { get; set; }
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
            public Guid? CandidateId { get; set; }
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
            public required string PackageName { get; set; }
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

    }
}
