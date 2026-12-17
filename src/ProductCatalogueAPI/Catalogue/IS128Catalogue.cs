using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Catalogue;

/// <summary>One read-only S-128 observation, with explicit fresh reads for irreversible work.</summary>
public interface IS128Catalogue
{
    /// <summary>Reads all supported identities and versions from a single cache generation.</summary>
    IReadOnlyList<CatalogueMember> Members { get; }
    /// <summary>Checks bounded cache age before spending a job attempt.</summary>
    bool IsAvailable { get; }
    /// <summary>Forces a new observation before handoff or authoritative confirmation.</summary>
    Task<IReadOnlyList<CatalogueMember>> ObserveAsync(CancellationToken token);
    /// <summary>Requires the S-102 marker and exact metadata in the native store.</summary>
    Task<bool> HasBathymetricRegistrationAsync(BathymetricRegistrationIdentity identity, CancellationToken token);
    /// <summary>Requires the exact accepted ENC identities and hashes in the native attachment.</summary>
    Task<bool> HasEncRegistrationAsync(EncEvidence evidence, CancellationToken token);
    /// <summary>Reads map metadata and membership from one cached observation.</summary>
    IReadOnlyList<CatalogueMapMember> MapMembers(CancellationToken token);
    /// <summary>WGS84 rectangles for the requested electronic product specification.</summary>
    Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token = default);
    /// <summary>Stored boundary in its original spatial reference.</summary>
    Task<string?> GetDatasetBoundary(string datasetName, string specification, CancellationToken token = default);
}

/// <summary>Read-back evidence for an accepted ENC edit, independent of the persistent package identifier.</summary>
public sealed record EncEvidence(Guid S101CandidateId, Guid S57CandidateId, string DatasetName, string SourceSha256, string IndexSha256, string SignatureSha256);

/// <summary>Metadata and geometry belonging to an exact member of one catalogue observation.</summary>
public sealed record CatalogueMapMember(CatalogueMember Member, string? Aoi, int? SpecificUsage, long? OptimumDisplayScale);
