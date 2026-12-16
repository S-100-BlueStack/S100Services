using DataCatalague.Api.Domain;
using DataCatalague.Api.PackageTypes;
using System.ComponentModel.DataAnnotations;

namespace DataCatalague.Api.Models.V1
{
    public sealed class CreatePackageRequest : IValidatableObject
    {
        /// <summary>Reads the uploaded ZIP referenced by AbsoluteUri. Supported for MarineAggregateExtraction, WorkZone, ENC, Landdata and CoastAndRock. Omit derived metadata and geometry.</summary>
        public bool ImportFromArchive { get; init; }

        /// <summary>Optional detailed Esri geometry groups. The nested Aoi is a fallback for explicitly requested calculation, not an override of EsriJSON.</summary>
        public PackageGeometry? DetailedGeometry { get; init; }

        [Required]
        public required string Category { get; init; }

        [Required]
        public required string AbsoluteUri { get; init; }

        public ulong Severity { get; init; } = ulong.MaxValue;

        public PackageMetaData? MetaData { get; init; } = null;

        /// <summary>Up to 200 distinct existing canonical Package IDs in caller order. Omit, send null or [] for none. Fixed at creation in both modes.</summary>
        public IReadOnlyList<string>? ReferencedPackageIds {
            get;
            // Direct service callers can retain the input across asynchronous archive and stream reads.
            init => field = value is null ? null : Array.AsReadOnly(value.ToArray());
        }

        /// <summary>Source description entries with optional part index/language and unchanged HTML.</summary>
        public PackageDescription[]? Descriptions { get; init; }

        /// <summary>Related chart numbers; null when no chart information is supplied.</summary>
        public PackageChart[]? Charts { get; init; }

        public DisplayScale? DisplayScale { get; init; } = null;

        /// <summary>Authoritative simplified AOI as an Esri JSON polygon string. Required for non-archive creation unless CalculateSimplifiedAoiIfMissing is true and valid details are supplied.</summary>
        public string? EsriJSON { get; init; }

        /// <summary>For non-archive creation, permits calculation from detailed geometry only when EsriJSON is omitted or null. A supplied AOI always takes precedence.</summary>
        public bool CalculateSimplifiedAoiIfMissing { get; init; } = false;

        /// <summary>Requires one authoritative geometry/metadata source for each creation mode.</summary>
        /// <param name="validationContext">The request validation context.</param>
        /// <returns>Contract violations for MVC and direct controller/service callers.</returns>
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) {
            if (this.ReferencedPackageIds is { Count: > 0 } ids) {
                var unique = new HashSet<string>(StringComparer.Ordinal);
                if (ids.Count > PackageIdList.MaximumIds || ids.Any(id => !PackageIdList.IsValidId(id) || !unique.Add(id))) {
                    yield return new ValidationResult(
                        "Supply up to 200 distinct canonical Package IDs of at most 200 UTF-16 code units without outer whitespace, controls, invalid Unicode or '::'.",
                        [nameof(this.ReferencedPackageIds)]);
                }
            }

            if (!this.ImportFromArchive) {
                if (ChartSubmissionArchive.Supports(this.Category)) {
                    yield return new ValidationResult("ENC, Landdata and CoastAndRock require archive import.", [nameof(this.ImportFromArchive)]);
                }
                if (this.EsriJSON is not null) {
                    if (PackageCreationGeometryValidation.GetJsonError(this.EsriJSON, nameof(this.EsriJSON), "rings", "curveRings") is { } error) {
                        yield return new ValidationResult(error, [nameof(this.EsriJSON)]);
                    }
                }
                else if (!this.CalculateSimplifiedAoiIfMissing || this.DetailedGeometry is null) {
                    yield return new ValidationResult("EsriJSON is required unless calculateSimplifiedAoiIfMissing is true and detailed geometry is supplied.", [nameof(this.EsriJSON)]);
                }
                if (this.DetailedGeometry is { } geometry) {
                    if (geometry.Points is null && geometry.Curves is null && geometry.Surfaces is null) {
                        yield return new ValidationResult("Detailed geometry must contain at least one group.", [nameof(this.DetailedGeometry)]);
                    }
                    if (geometry.Aoi is null) {
                        yield return new ValidationResult("DetailedGeometry.Aoi is required by the detailed geometry contract.", ["DetailedGeometry.Aoi"]);
                    }
                    else if (this.EsriJSON is null && this.CalculateSimplifiedAoiIfMissing
                        && PackageCreationGeometryValidation.GetJsonError(geometry.Aoi, "DetailedGeometry.Aoi", "rings", "curveRings") is { } fallbackError) {
                        yield return new ValidationResult(fallbackError, ["DetailedGeometry.Aoi"]);
                    }
                    if (geometry.Points is not null && PackageCreationGeometryValidation.GetJsonError(geometry.Points, "DetailedGeometry.Points", "points") is { } pointsError) {
                        yield return new ValidationResult(pointsError, ["DetailedGeometry.Points"]);
                    }
                    if (geometry.Curves is not null && PackageCreationGeometryValidation.GetJsonError(geometry.Curves, "DetailedGeometry.Curves", "paths", "curvePaths") is { } curvesError) {
                        yield return new ValidationResult(curvesError, ["DetailedGeometry.Curves"]);
                    }
                    if (geometry.Surfaces is not null && PackageCreationGeometryValidation.GetJsonError(geometry.Surfaces, "DetailedGeometry.Surfaces", "rings", "curveRings") is { } surfacesError) {
                        yield return new ValidationResult(surfacesError, ["DetailedGeometry.Surfaces"]);
                    }
                }
                yield break;
            }
            if (this.Category is not ("MarineAggregateExtraction" or "WorkZone") && !ChartSubmissionArchive.Supports(this.Category)) {
                yield return new ValidationResult("Archive import is supported for MarineAggregateExtraction, WorkZone, ENC, Landdata and CoastAndRock.", [nameof(this.Category)]);
            }
            // System.Uri normalizes a bare database://UUID authority to a root path.
            if (!Uri.TryCreate(this.AbsoluteUri, UriKind.Absolute, out var uri) || uri.Scheme != "database"
                || !Guid.TryParse(uri.Host, out var id) || id == Guid.Empty
                || uri.AbsolutePath is not ("" or "/") || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0 || !uri.IsDefaultPort) {
                yield return new ValidationResult("Archive import requires an upload-issued database://UUID URI.", [nameof(this.AbsoluteUri)]);
            }
            if (this.EsriJSON is not null || this.DetailedGeometry is not null || this.MetaData is not null || this.Descriptions is not null || this.Charts is not null) {
                yield return new ValidationResult("Do not supply geometry, metadata, descriptions or charts when importing their values from an archive.", [nameof(this.ImportFromArchive)]);
            }
        }
    }

    public sealed class UploadFileRequest
    {
        [Required]
        public required IFormFile File { get; init; }
    }
}
