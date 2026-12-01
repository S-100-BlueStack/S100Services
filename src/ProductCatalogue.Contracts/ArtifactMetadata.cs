namespace ProductCatalogue.Contracts;

/// <summary>Identifies immutable artifact bytes and their catalogue ownership.</summary>
/// <param name="ArtifactId">Stable artifact identifier.</param>
/// <param name="ProductId">Product owning the independently versioned track.</param>
/// <param name="RevisionId">Revision that produced the artifact, if associated with one.</param>
/// <param name="Specification">Catalogue product specification of the owning track.</param>
/// <param name="Kind">Persisted artifact type.</param>
/// <param name="FileName">Original name recorded for download.</param>
/// <param name="ContentType">Media type recorded with the artifact.</param>
/// <param name="Bytes">Length of the stored bytes.</param>
/// <param name="Sha256">Lowercase hexadecimal SHA-256 digest of the stored bytes.</param>
/// <param name="CreatedAtUtc">UTC time when the artifact was recorded.</param>
public sealed record ArtifactMetadata(Guid ArtifactId, Guid ProductId, Guid? RevisionId, string Specification, string Kind,
    string FileName, string ContentType, long Bytes, string Sha256, DateTimeOffset CreatedAtUtc);
