using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Controllers;
using System.Security.Cryptography;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Verifies artifact ownership and byte streaming against SQL Server's sequential reader.</summary>
[Trait("Category", "Sql")]
public sealed class ScheduledArtifactSqlTests
{
    /// <summary>Retrieves one immutable artifact by ID, matching its stored size, hash and revision ownership.</summary>
    [DpcSqlFact]
    public async Task ArtifactsCanBeListedWithoutBinaryContentAndDownloadedByIdentity() {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        var productId = Guid.NewGuid();
        var trackId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var bytes = "immutable exchange set"u8.ToArray();
        var sha = SHA256.HashData(bytes);
        await db.ExecuteAsync("""
            INSERT dbo.Product(product_id, dataset_name, created_at_utc) VALUES (@ProductId, '101DK123', SYSUTCDATETIME());
            INSERT dbo.ProductExportTrack(product_export_track_id, product_id, product_specification, export_engine,
                state, published_edition, published_update, updated_at_utc)
            VALUES (@TrackId, @ProductId, 'S101', 'IsoIec8211', 1, 0, 0, SYSUTCDATETIME());
            INSERT dbo.ProductRevision(product_revision_id, product_export_track_id, revision_type, edition_number, update_number,
                dataset_yaml, created_at_utc)
            VALUES (@RevisionId, @TrackId, 'NewEdition', 1, 0, N'', SYSUTCDATETIME());
            INSERT dbo.ProductArtifact(product_artifact_id, product_export_track_id, product_revision_id, artifact_kind,
                file_name, media_type, content, sha256, created_at_utc)
            VALUES (@ArtifactId, @TrackId, @RevisionId, 'ExchangeSet', N'cell.zip', N'application/zip', @Bytes, @Sha, SYSUTCDATETIME());
            """, new { ProductId = productId, TrackId = trackId, RevisionId = revisionId, ArtifactId = artifactId, Bytes = bytes, Sha = sha });
        var query = db.CreateArtifactQuery();

        var metadata = Assert.Single(await query.ListAsync(productId, revisionId, 0, 10, default));
        Assert.Equal(metadata, await query.GetAsync(artifactId, default));
        Assert.Equal(productId, metadata.ProductId);
        Assert.Equal(revisionId, metadata.RevisionId);
        Assert.Equal(artifactId, metadata.ArtifactId);
        Assert.Equal(Convert.ToHexStringLower(sha), metadata.Sha256);
        Assert.Equal(bytes.Length, metadata.Bytes);
        Assert.Empty(await query.ListAsync(Guid.NewGuid(), revisionId, 0, 10, default));

        using var buffer = new MemoryStream();
        var found = await query.StreamAsync(artifactId, async (fileName, contentType, length, stream, token) => {
            Assert.Equal("cell.zip", fileName);
            Assert.Equal("application/zip", contentType);
            Assert.Equal(bytes.Length, length);
            await stream.CopyToAsync(buffer, token);
        }, default);
        Assert.True(found);
        Assert.Equal(bytes, buffer.ToArray());

        using var body = new MemoryStream();
        var context = new DefaultHttpContext();
        context.Response.Body = body;
        var controller = new ArtifactController(query) { ControllerContext = new() { HttpContext = context } };
        Assert.IsType<EmptyResult>(await controller.Download(artifactId, default));
        Assert.Contains("cell.zip", context.Response.Headers.ContentDisposition.ToString());
        Assert.Equal("application/zip", context.Response.ContentType);
        Assert.Equal(bytes, body.ToArray());
    }
}
