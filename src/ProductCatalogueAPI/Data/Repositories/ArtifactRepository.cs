using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Models;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Stores immutable worker files and the explicitly editable operator attachments.</summary>
internal sealed class ArtifactRepository(SqlSession db)
{
    internal Task<CandidateArtifact[]> List(string datasetName) =>
        db.Rows<CandidateArtifact>("""
            SELECT a.artifact_id,a.candidate_id,a.kind,a.file_name,DATALENGTH(a.content) AS Bytes,a.sha256,a.created_at_utc
            FROM dbo.CandidateArtifact a JOIN dbo.Candidate c ON a.candidate_id=c.candidate_id
            JOIN dbo.Product p ON c.product_id=p.product_id WHERE p.dataset_name=@datasetName ORDER BY a.created_at_utc DESC
            """, new { datasetName });

    internal Task<StoredArtifact?> Download(Guid artifactId) =>
        db.Find<StoredArtifact>("SELECT file_name,content,sha256 FROM dbo.CandidateArtifact WHERE artifact_id=@artifactId", new { artifactId });

    /// <summary>Reject corrupt bytes before returning an immutable file to the assigned worker.</summary>
    internal async Task<byte[]> ReadVerified(Guid candidate, string kind, Guid? artifact = null) =>
        (await Load(candidate, kind, artifact)).VerifiedContent();

    private Task<StoredArtifact> Load(Guid candidate, string kind, Guid? artifact) =>
        db.One<StoredArtifact>("""
            SELECT file_name,content,sha256 FROM dbo.CandidateArtifact
            WHERE candidate_id=@candidate AND kind=@kind AND (@artifact IS NULL OR artifact_id=@artifact)
            """, new { candidate, kind, artifact });

    internal Task<string> Digest(Guid candidateId, string kind) =>
        db.One<string>("SELECT sha256 FROM dbo.CandidateArtifact WHERE candidate_id=@candidateId AND kind=@kind", new { candidateId, kind });

    internal Task Insert(Guid artifact, Guid candidateId, string kind, StoredArtifact file) =>
        db.Exec("""
            INSERT dbo.CandidateArtifact(artifact_id,candidate_id,kind,file_name,content,sha256)
            VALUES(@artifact,@candidateId,@kind,@FileName,@Content,@Sha256)
            """, new { artifact, candidateId, kind, file.FileName, file.Content, file.Sha256 });

    internal Task<int> RemoveSupportingFile(Guid artifact, Guid candidateId) =>
        db.Exec("DELETE dbo.CandidateArtifact WHERE artifact_id=@artifact AND candidate_id=@candidateId AND kind='SupportingFile'",
            new { artifact, candidateId });
}
