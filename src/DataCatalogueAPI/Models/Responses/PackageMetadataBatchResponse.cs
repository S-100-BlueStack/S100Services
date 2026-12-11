namespace DataCatalague.Api.Models.V1;

/// <summary>Partitions the requested Package IDs into found and genuinely missing results.</summary>
/// <param name="Items">Ordinary Package metadata without edit context, in relative request order.</param>
/// <param name="MissingPackageIds">Genuinely missing IDs, in relative request order.</param>
public sealed record PackageMetadataBatchResponse(IReadOnlyList<PackageResponse> Items, IReadOnlyList<string> MissingPackageIds);
