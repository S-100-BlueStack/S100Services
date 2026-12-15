namespace ProductCatalogue.Contracts;

/// <summary>Exact accepted package and its immutable artifacts for an authorized S-128 writer.</summary>
public sealed record AcceptedEncPublication(Guid PackageId, string? S57DatasetName, int S57Edition, int S57Update,
    string S101DatasetName, int S101Edition, int S101Update, DateTime DetectedAtUtc, string DatasetYaml,
    byte[] CompilerIndex, byte[] CatalogueSignature, int S57BaseEdition, int S57BaseUpdate, int S101BaseEdition, int S101BaseUpdate)
{
    /// <summary>Distinguishes real distributor evidence from development-only simulated acceptance.</summary>
    public SendToIcEncMode Mode { get; init; } = SendToIcEncMode.Disabled;

    /// <summary>Earliest source observation that must be replayed after publishing the pair.</summary>
    public DateTime? ReplayFromUtc { get; init; }

    /// <summary>Cutoff of the exact source observation used to build the accepted S-57 candidate.</summary>
    public DateTime S57DetectedAtUtc { get; init; }

    /// <summary>Exact accepted S-57 revision verified before SQL finalization.</summary>
    public Guid S57RevisionId { get; init; }

    /// <summary>Exact accepted S-101 revision whose snapshot and metadata are published.</summary>
    public Guid S101RevisionId { get; init; }
}
