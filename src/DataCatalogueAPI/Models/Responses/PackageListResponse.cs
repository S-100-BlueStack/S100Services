using DataCatalague.Api.Models.V1;
using System.Text.Json.Serialization;

namespace DataCatalague.Api.Models;

/// <summary>A page of package metadata with a search acknowledgment when requested.</summary>
public sealed class PackageListResponse : PagedResponse<PackageResponse>
{
    /// <summary>The trimmed q value, including an empty string when explicitly browsing. Omitted when q is absent.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AppliedQuery { get; init; }
}
