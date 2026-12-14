namespace ProductCatalogue.Contracts;

/// <summary>Version-specific metadata established by the actual S-102 validation adapter.</summary>
/// <param name="IssueDate">Producer-declared issue date, never substituted with the application date.</param>
/// <param name="NotForNavigation">Navigation suitability established from the accepted product metadata.</param>
public sealed record BathymetricRegistrationMetadata(DateOnly IssueDate, bool NotForNavigation);

/// <summary>API-verified evidence bound to the exact persisted exchange set and validation report.</summary>
/// <param name="Metadata">Verified S-128 registration metadata.</param>
/// <param name="ExchangeSha256">Uppercase hexadecimal SHA-256 of the entire exchange-set ZIP.</param>
/// <param name="ReportSha256">Uppercase hexadecimal SHA-256 of the associated technical validation report.</param>
public sealed record BathymetricValidatedEvidence(BathymetricRegistrationMetadata Metadata, string ExchangeSha256, string ReportSha256);

/// <summary>Immutable accepted standalone application input; contains no ENC package identity.</summary>
/// <param name="DatasetName">Canonical S-102 dataset name.</param>
/// <param name="RevisionId">Exact accepted candidate revision.</param>
/// <param name="DeliveryId">Exact accepted handoff.</param>
/// <param name="PublishedEdition">Authoritative base edition reserved by the producer.</param>
/// <param name="Edition">Accepted new edition; S-102 workflow uses update zero.</param>
/// <param name="ThroughUtc">Original source observation cutoff.</param>
/// <param name="Mode">Persisted delivery mode.</param>
/// <param name="Evidence">Validation evidence and authoritative metadata for the exact accepted bytes.</param>
/// <param name="Manual">True for a Development-only export that must not consume detector observations.</param>
public sealed record AcceptedBathymetricPublication(string DatasetName, Guid RevisionId, Guid DeliveryId, int PublishedEdition, int Edition,
    DateTimeOffset ThroughUtc, SendToIcEncMode Mode, BathymetricValidatedEvidence Evidence, bool Manual)
{
    /// <summary>Standalone application specification.</summary>
    public string ProductSpecification => "S-102";
    /// <summary>The required authoritative base update.</summary>
    public int PublishedUpdate => 0;
    /// <summary>The accepted candidate update.</summary>
    public int Update => 0;
}
