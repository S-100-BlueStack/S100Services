using System.ComponentModel.DataAnnotations;

namespace DataCatalague.Api.Models.V1;

public sealed class PackageMetadataBatchRequest
{
    internal const int MaximumIds = 200;
    internal const int MaximumIdLength = 200;

    /// <summary>Distinct exact canonical IDs, each at most 200 decoded UTF-16 code units.</summary>
    [Required, MinLength(1), MaxLength(MaximumIds)]
    public required string?[] PackageIds { get; init; }
}
