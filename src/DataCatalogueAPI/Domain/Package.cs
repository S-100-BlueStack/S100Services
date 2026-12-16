using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents;


namespace DataCatalague.Api.Domain
{
    public record DisplayScale(long maximumDisplayScale = 1, long minimumDisplayScale = 19999999);

    /// <summary>References to the complete detail geometries, separate from the package AOI.</summary>
    /// <param name="PointRef">The point geometry reference when stored as exactly one feature; otherwise null.</param>
    /// <param name="CurveRef">The multipart curve reference, if present.</param>
    /// <param name="SurfaceRef">The polygon reference, if present.</param>
    public record DetailedGeometry(string? PointRef, string? CurveRef, string? SurfaceRef)
    {
        /// <summary>All point feature references; a Multipoint feature contributes one reference.</summary>
        public IReadOnlyList<string> PointRefs { get; init; } = PointRef is null ? [] : [PointRef];
    }

    /// <summary>An ordered Package description entry with its stored HTML.</summary>
    /// <param name="Language">The language value, or null when unspecified.</param>
    /// <param name="Description">The stored description, including any HTML markup.</param>
    public record PackageDescription(string? Language, string Description);

    /// <summary>A related chart, preserving the association between national and international numbers.</summary>
    /// <param name="ChartNumber">The source chart number as text, including any leading zeroes.</param>
    /// <param name="InternationalNumber">The international chart number, if supplied.</param>
    public record PackageChart(string? ChartNumber, long? InternationalNumber);

    public record PackageMetaData(string? ShortId, string? Type, string? Title, string? Source, string? RefId, DateTimeOffset? CreatedUTC);
}

namespace DataCatalague.Api.Domain
{  
    public class Package : Aggregate<PackageState>
    {
        public async Task CreatePackage(
                    string PackageId,
                    string Category,
                    string FileName,
                    string AbsoluteUri,
                    string GeometryRef,
                    ulong Severity,
                    PackageMetaData? MetaData,
                    DisplayScale? DisplayScale,
                    DetailedGeometry? DetailedGeometry = null,
                    PackageDescription[]? Descriptions = null,
                    PackageChart[]? Charts = null,
                    string? actor = null,
                    IReadOnlyList<string>? referencedPackageIds = null) {
            this.EnsureDoesntExist();
            if (referencedPackageIds?.Contains(PackageId, StringComparer.Ordinal) == true) {
                throw new ArgumentException("A Package cannot reference itself.", nameof(referencedPackageIds));
            }
            this.Apply(new V1.PackageCreated(PackageId, Category, FileName, AbsoluteUri, GeometryRef, MetaData, DisplayScale, DateTime.UtcNow, Descriptions, Charts, actor) {
                ReferencedPackageIds = referencedPackageIds ?? [],
            });
            this.Apply(new V1.SeverityUpdated(Severity, DateTime.UtcNow, actor));
            if (DetailedGeometry is not null) {
                this.Apply(new V1.DetailedGeometryAdded(DetailedGeometry.PointRef, DetailedGeometry.CurveRef, DetailedGeometry.SurfaceRef, DateTime.UtcNow, DetailedGeometry.PointRefs.ToArray(), actor));
            }
        }

        /// <summary>Records the AOI and detail references together so replay cannot expose mismatched geometries.</summary>
        public Task ReplaceGeometry(string aoi, DetailedGeometry details, string? requestHash = null, string? actor = null) {
            this.EnsureExists();
            if (requestHash is not null && this.State.GeometryRequestHash == requestHash) { return Task.CompletedTask; }
            this.Apply(new V1.GeometryReplaced(aoi, details, DateTimeOffset.UtcNow, requestHash, actor));
            return Task.CompletedTask;
        }

        public Task AddDetailedGeometry(string? PointRef, string? CurveRef, string? SurfaceRef, IReadOnlyList<string>? PointRefs = null, string? actor = null) {
            this.EnsureExists();
            this.Apply(new V1.DetailedGeometryAdded(PointRef, CurveRef, SurfaceRef, DateTime.UtcNow, PointRefs?.ToArray(), actor));
            return Task.CompletedTask;
        }

        public Task ChangeDiscarded(Guid operationId, bool discarded, string? reason, string actor) {
            this.EnsureExists();
            if (discarded) {
                this.Apply(new V1.PackageDiscarded(operationId, reason!, actor, DateTimeOffset.UtcNow));
            }
            else {
                this.Apply(new V1.PackageReopened(operationId, actor, DateTimeOffset.UtcNow));
            }
            return Task.CompletedTask;
        }

        public async Task UpdateSeverity(
                    ulong Severity,
                    string? actor = null
            ) {
            this.EnsureExists();
            this.Apply(new V1.SeverityUpdated(Severity, DateTime.UtcNow, actor));
        }
    }

    internal sealed record PackageAssignmentSnapshot(string[] PipelineIds, bool Discarded)
    {
        public string Status => PipelineIds.Length > 0 ? "assigned" : Discarded ? "discarded" : "notAssigned";
    }

    public record PackageId(string Value) : Id(Value);

    public record PackageState : State<PackageState>
    {
        public PackageId? Id { get; set; }

        public CategoryId? Category { get; set; }

        public string FileName { get; set; } = string.Empty;

        public Uri? AbsoluteUri { get; set; }

        public string? GeometryRef { get; set; }

        /// <summary>The last committed replacement request fingerprint, used to avoid duplicate geometry writes.</summary>
        public string? GeometryRequestHash { get; init; }

        public ulong? Severity { get; set; } = ulong.MaxValue;

        /// <summary>The complete geometries referenced by the latest DetailedGeometryAdded event.</summary>
        public DetailedGeometry? DetailedGeometry { get; init; }

        public PackageMetaData? MetaData { get; set; } = null;

        public IReadOnlyList<string> ReferencedPackageIds { get; private init; } = [];

        /// <summary>Current descriptions, preserving order and exact stored HTML.</summary>
        public PackageDescription[]? Descriptions { get; init; }

        /// <summary>Related charts, or null when the source has no chart references.</summary>
        public PackageChart[]? Charts { get; init; }

        public DisplayScale? DisplayScale { get; init; } = null;

        public DateTimeOffset LastUpdatedUtc { get; set; }

        public bool IsDiscarded { get; init; }

        // Listing captures status and binding IDs once, before filtering and paging.
        internal PackageAssignmentSnapshot? AssignmentSnapshot { get; init; }

        public PackageState() {
            this.On<V1.PackageDiscarded>((state, _) => state with { IsDiscarded = true });
            this.On<V1.PackageReopened>((state, _) => state with { IsDiscarded = false });
            this.On<V1.PackageCreated>(PackageCreated);
            this.On<V1.GeometryReplaced>((state, e) => state with { GeometryRef = e.Aoi, DetailedGeometry = e.Details, GeometryRequestHash = e.RequestHash, LastUpdatedUtc = e.UTC });
            this.On<V1.DescriptionsUpdated>((state, e) => state with { Descriptions = e.Descriptions?.ToArray(), LastUpdatedUtc = e.UTC });
            this.On<V1.MetadataUpdated>((state, e) => state with { MetaData = PackageMetadataEdit.Apply(state.MetaData, e), LastUpdatedUtc = e.UTC });
            this.On<V1.SeverityUpdated>((state, e) => state with { Severity = e.Severity, LastUpdatedUtc = e.UTC });
            this.On<V1.DetailedGeometryAdded>((state, e) => state with { GeometryRequestHash = null, DetailedGeometry = new(e.PointRef, e.CurveRef, e.SurfaceRef) { PointRefs = e.PointRefs?.ToArray() ?? (e.PointRef is null ? [] : [e.PointRef]) }, LastUpdatedUtc = e.UTC });
        }

        static PackageState PackageCreated(PackageState state, V1.PackageCreated e)
            => state with {
                Id = new(e.PackageId),
                Category = new(e.Category),
                FileName = e.FileName,
                AbsoluteUri = new(e.AbsoluteUri),
                GeometryRef = e.GeometryRef,
                MetaData = e.MetaData,
                ReferencedPackageIds = e.ReferencedPackageIds,
                Descriptions = e.Descriptions?.ToArray(),
                Charts = e.Charts,
                DisplayScale = e.DisplayScale,
                LastUpdatedUtc = e.UTC,
            };
    }
}

namespace DataCatalague.Api.Domain.Commands
{

    public static class PackagesCommands
    {
        public record CreatePackage(string PackageId, string Category, string FileName, string AbsoluteUri,
            string GeometryRef, ulong Severity, PackageMetaData? MetaData, DisplayScale? DisplayScale,
            DetailedGeometry? DetailedGeometry = null, PackageDescription[]? Descriptions = null,
            PackageChart[]? Charts = null, string? Actor = null, IReadOnlyList<string>? ReferencedPackageIds = null);

        public record AddDetailedGeometry(string PackageId, string? PointRef, string? CurveRef, string? SurfaceRef, IReadOnlyList<string>? PointRefs = null, string? Actor = null);

        /// <summary>Replaces the complete geometry reference set of an existing package.</summary>
        public record ReplaceGeometry(string PackageId, string Aoi, DetailedGeometry Details, string? RequestHash = null, string? Actor = null);

        public record ChangeDiscarded(string PackageId, Guid OperationId, bool Discarded, string? Reason, string Actor);

        public record UpdateSeverity(string PackageId, ulong Severity, string? Actor = null);
    }
}

namespace DataCatalague.Api.Domain.Events
{
    public static class PackagesEvents
    {
        public static class V1
        {
            [EventType("V1.PackageCreated")]
            public record PackageCreated(
                    string PackageId,
                    string Category,
                    string FileName,
                    string AbsoluteUri,
                    string GeometryRef,
                    PackageMetaData? MetaData,
                    DisplayScale? DisplayScale,
                    DateTimeOffset UTC,
                    PackageDescription[]? Descriptions = null, PackageChart[]? Charts = null, string? Actor = null
                )
            {
                // In-memory replay and projection share the stored event. Freeze the input once.
                public IReadOnlyList<string> ReferencedPackageIds {
                    get;
                    init => field = value is null or { Count: 0 } ? [] : Array.AsReadOnly(value.ToArray());
                } = [];
            }

            [EventType("V1.DetailedGeometryAdded")]
            public record DetailedGeometryAdded(string? PointRef, string? CurveRef, string? SurfaceRef, DateTimeOffset UTC, IReadOnlyList<string>? PointRefs = null, string? Actor = null);

            /// <summary>The complete geometry reference set committed by a replacement request.</summary>
            [EventType("V1.GeometryReplaced")]
            public record GeometryReplaced(string Aoi, DetailedGeometry Details, DateTimeOffset UTC, string? RequestHash = null, string? Actor = null)
            {
                [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
                public PackageGeometryChange? GeometryChange { get; init; }
            }

            public interface IPackageOperation
            {
                Guid OperationId { get; }
                string Actor { get; }
                DateTimeOffset UTC { get; }
            }

            [EventType("V1.PackageDiscarded")]
            public record PackageDiscarded(Guid OperationId, string Reason, string Actor, DateTimeOffset UTC) : IPackageOperation;

            [EventType("V1.PackageReopened")]
            public record PackageReopened(Guid OperationId, string Actor, DateTimeOffset UTC) : IPackageOperation;

            [EventType("V1.MetadataUpdated")]
            public record MetadataUpdated(
                IReadOnlyDictionary<string, string?> Changes, DateTimeOffset UTC, string Actor, Guid EditOperationId);

            [EventType("V1.DescriptionsUpdated")]
            public sealed record DescriptionsUpdated
            {
                public DescriptionsUpdated(IReadOnlyList<PackageDescription>? descriptions, DateTimeOffset utc, string actor, Guid editOperationId) {
                    // The stream and every history read share this immutable snapshot.
                    this.Descriptions = descriptions is null ? null : Array.AsReadOnly(descriptions.ToArray());
                    this.UTC = utc;
                    this.Actor = actor;
                    this.EditOperationId = editOperationId;
                }

                public IReadOnlyList<PackageDescription>? Descriptions { get; }
                public DateTimeOffset UTC { get; }
                public string Actor { get; }
                public Guid EditOperationId { get; }
            }

            [EventType("V1.SeverityUpdated")]
            public record SeverityUpdated(
                    ulong Severity,
                    DateTimeOffset UTC,
                    string? Actor = null
                )
            {
                [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
                public Guid? EditOperationId { get; init; }
            }
        }
    }
}
