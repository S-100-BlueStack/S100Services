using System.Security.Cryptography;

namespace ProductCatalogueAPI.Models;

/// <summary>Validates persisted file integrity at both worker and operator download boundaries.</summary>
internal sealed record StoredArtifact(string FileName, byte[] Content, string Sha256)
{
    internal byte[] VerifiedContent() {
        WorkflowConflict.Require(Convert.ToHexString(SHA256.HashData(Content)) == Sha256);
        return Content;
    }
}
