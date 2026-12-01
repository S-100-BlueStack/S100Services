namespace ProductCatalogue.Contracts;

/// <summary>Exact accepted package and its immutable artifacts for an authorized S-128 writer.</summary>
public sealed record AcceptedEncPublication(Guid PackageId, string S57DatasetName, int S57Edition, int S57Update,
    string S101DatasetName, int S101Edition, int S101Update, DateTime DetectedAtUtc, string DatasetYaml,
    byte[] CompilerIndex, byte[] CatalogueSignature, int S57BaseEdition, int S57BaseUpdate, int S101BaseEdition, int S101BaseUpdate);
