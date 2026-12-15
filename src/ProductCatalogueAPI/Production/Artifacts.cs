using System.Security.Cryptography;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using static ProductCatalogueAPI.Production.WorkflowConflict;

namespace ProductCatalogueAPI.Production;

public sealed partial class PackageWorkflow
{
    internal Task<CandidateArtifact[]> Artifacts(string datasetName, CancellationToken token) =>
        store.Run(token, s => s.Rows<CandidateArtifact>("""
            SELECT a.artifact_id,a.candidate_id,a.kind,a.file_name,DATALENGTH(a.content) AS Bytes,a.sha256,a.created_at_utc
            FROM dbo.CandidateArtifact a JOIN dbo.Candidate c ON a.candidate_id=c.candidate_id
            JOIN dbo.Product p ON c.product_id=p.product_id WHERE p.dataset_name=@datasetName ORDER BY a.created_at_utc DESC
            """, new { datasetName }), true);

    internal Task<DownloadFile?> Download(Guid artifactId, CancellationToken token) => store.Run(token,
        s => s.Find<DownloadFile>("SELECT file_name,content,sha256 FROM dbo.CandidateArtifact WHERE artifact_id=@artifactId", new { artifactId }), true);

    internal sealed record DownloadFile(string FileName, byte[] Content, string Sha256);

    /// <summary>Only operator attachments may change. The first handoff reservation permanently freezes them.</summary>
    internal Task<Guid> SupportingFile(string name, string snapshot, string actor, Guid? remove, string? fileName, byte[]? content, CancellationToken token) =>
        store.Run(token, async sql => {
            var id = await sql.PackageFor(name) ?? throw new WorkflowConflict();
            var package = await sql.Load(id);
            Require(!package.Held && !package.CatalogueConflict && !package.Protected && package.Jobs.Count == 0 &&
                package.Project(Mode(package)).ActionSnapshot == snapshot && Membership.Matches(package, catalogue.Members));
            var product = package.Products.Single(x => x.DatasetName.Equals(name, StringComparison.OrdinalIgnoreCase));
            var c = product.Current ?? throw new WorkflowConflict();
            Require(c.Status is LifecycleStatus.ReadyForDistribution or LifecycleStatus.Error && c.Deliveries.Length == 0);
            var artifact = remove ?? Guid.NewGuid();
            if (remove != null)
                Require(await sql.Exec("DELETE dbo.CandidateArtifact WHERE artifact_id=@artifact AND candidate_id=@CandidateId AND kind='SupportingFile'",
                    new { artifact, c.CandidateId }) == 1);
            else {
                Require(SafeName(fileName) && content is { Length: > 0 and <= 8388608 });
                await sql.Exec("""
                    INSERT dbo.CandidateArtifact(artifact_id,candidate_id,kind,file_name,content,sha256)
                    VALUES(@artifact,@CandidateId,'SupportingFile',@fileName,@content,@sha256)
                    """, new { artifact, c.CandidateId, fileName, content, sha256 = Convert.ToHexString(SHA256.HashData(content!)) });
            }
            await sql.Record(id, remove.HasValue ? "SupportingFileRemoved" : "SupportingFileAdded", actor, product.ProductId);
            return artifact;
        });
}