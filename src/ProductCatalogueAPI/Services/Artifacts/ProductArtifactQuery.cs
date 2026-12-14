using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Artifacts;

/// <summary>Reads existing immutable artifact records from the System database.</summary>
/// <param name="connections">Factory for the API-owned System database.</param>
public sealed class ProductArtifactQuery(DbConnectionFactory connections)
{
    private const string Columns = """
        a.product_artifact_id AS ArtifactId, t.product_id AS ProductId, a.product_revision_id AS RevisionId,
        t.product_specification AS Specification, a.artifact_kind AS Kind, a.file_name AS FileName,
        a.media_type AS ContentType, DATALENGTH(a.content) AS Bytes,
        LOWER(CONVERT(varchar(64), a.sha256, 2)) AS Sha256,
        TODATETIMEOFFSET(a.created_at_utc, '+00:00') AS CreatedAtUtc
        """;

    /// <summary>Lists artifacts owned by the exact product, revision or both without loading their contents.</summary>
    /// <param name="productId">Optional product identifier.</param>
    /// <param name="revisionId">Optional revision identifier.</param>
    /// <param name="offset">Number of ordered results to skip.</param>
    /// <param name="limit">Maximum results on this page.</param>
    /// <param name="token">Cancels the query.</param>
    /// <param name="specification">Optional exact specification to filter before paging.</param>
    /// <returns>Artifact records in reverse creation order.</returns>
    public async Task<IReadOnlyList<ArtifactMetadata>> ListAsync(Guid? productId, Guid? revisionId, int offset, int limit, CancellationToken token, ProductSpecification? specification = null) {
        await using var db = (SqlConnection)connections.Create();
        var rows = await db.QueryAsync<ArtifactMetadata>(new CommandDefinition($"""
            SELECT {Columns}
            FROM dbo.ProductArtifact a
            INNER JOIN dbo.ProductExportTrack t ON t.product_export_track_id = a.product_export_track_id
            WHERE (@ProductId IS NULL OR t.product_id = @ProductId)
                AND (@RevisionId IS NULL OR a.product_revision_id = @RevisionId)
                AND (@Specification IS NULL OR t.product_specification = @Specification)
            ORDER BY a.created_at_utc DESC, a.product_artifact_id DESC
            OFFSET @Offset ROWS FETCH NEXT @Limit ROWS ONLY;
            """, new { ProductId = productId, RevisionId = revisionId, Offset = offset, Limit = limit, Specification = specification?.ToString() }, cancellationToken: token));
        return rows.AsList();
    }

    /// <summary>Gets artifact ownership, hash and download details without loading its contents.</summary>
    /// <param name="id">Artifact identifier.</param>
    /// <param name="token">Cancels the query.</param>
    /// <returns>Metadata if the artifact exists.</returns>
    public async Task<ArtifactMetadata?> GetAsync(Guid id, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        return await db.QuerySingleOrDefaultAsync<ArtifactMetadata>(new CommandDefinition($"""
            SELECT {Columns}
            FROM dbo.ProductArtifact a
            INNER JOIN dbo.ProductExportTrack t ON t.product_export_track_id = a.product_export_track_id
            WHERE a.product_artifact_id = @Id;
            """, new { Id = id }, cancellationToken: token));
    }

    /// <summary>Adds an operator-supplied supporting file only to the exact current unsent revision.</summary>
    internal async Task<Guid?> AddSupportingFileAsync(Guid revisionId, string name, Stream content, byte[] hash, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var command = db.CreateCommand();
        command.CommandText = """
            DECLARE @Id uniqueidentifier = NEWID();
            INSERT dbo.ProductArtifact(product_artifact_id, product_export_track_id, product_revision_id, artifact_kind,
                file_name, media_type, content, sha256, created_at_utc)
            SELECT @Id, t.product_export_track_id, r.product_revision_id, 'SupportingFile', @Name, 'application/octet-stream',
                @Content, @Hash, SYSUTCDATETIME()
            FROM dbo.ProductRevision r
            JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) ON t.product_export_track_id = r.product_export_track_id
            WHERE r.product_revision_id = @RevisionId AND t.state IN (@Ready, @Error)
              AND r.edition_number = t.candidate_edition AND r.update_number = t.candidate_update
              AND r.product_revision_id = (SELECT TOP (1) newer.product_revision_id FROM dbo.ProductRevision newer WITH (UPDLOCK, HOLDLOCK)
                  WHERE newer.product_export_track_id = t.product_export_track_id ORDER BY created_at_utc DESC, product_revision_id DESC)
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK) WHERE d.product_revision_id = r.product_revision_id);
            IF @@ROWCOUNT = 1 SELECT @Id;
            """;
        command.Parameters.Add("@RevisionId", SqlDbType.UniqueIdentifier).Value = revisionId;
        command.Parameters.Add("@Ready", SqlDbType.Int).Value = (int)ProductState.ReadyForDistribution;
        command.Parameters.Add("@Error", SqlDbType.Int).Value = (int)ProductState.Error;
        command.Parameters.Add("@Name", SqlDbType.NVarChar, 255).Value = name;
        command.Parameters.Add("@Content", SqlDbType.VarBinary, -1).Value = content;
        command.Parameters.Add("@Hash", SqlDbType.Binary, 32).Value = hash;
        return await command.ExecuteScalarAsync(token) is Guid id ? id : null;
    }

    /// <summary>Removes only a supporting file on the same unsent current revision.</summary>
    internal async Task<bool> RemoveSupportingFileAsync(Guid id, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        return await db.ExecuteAsync(new CommandDefinition("""
            DELETE a FROM dbo.ProductArtifact a
            JOIN dbo.ProductRevision r ON r.product_revision_id = a.product_revision_id
            JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) ON t.product_export_track_id = r.product_export_track_id
            WHERE a.product_artifact_id = @Id AND a.artifact_kind = 'SupportingFile' AND t.state IN @States
              AND r.edition_number = t.candidate_edition AND r.update_number = t.candidate_update
              AND r.product_revision_id = (SELECT TOP (1) newer.product_revision_id FROM dbo.ProductRevision newer WITH (UPDLOCK, HOLDLOCK)
                  WHERE newer.product_export_track_id = t.product_export_track_id ORDER BY created_at_utc DESC, product_revision_id DESC)
              AND NOT EXISTS (SELECT 1 FROM dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK) WHERE d.product_revision_id = r.product_revision_id);
            """, new { Id = id, States = new[] { (int)ProductState.ReadyForDistribution, (int)ProductState.Error } },
            cancellationToken: token)) == 1;
    }

    /// <summary>Streams one authorized artifact without buffering the SQL varbinary value.</summary>
    /// <param name="id">Artifact identifier.</param>
    /// <param name="destination">Callback which writes the stream before the SQL reader is disposed.</param>
    /// <param name="token">Cancels the query and stream copy.</param>
    /// <returns>Whether an artifact with the requested identifier was found.</returns>
    internal async Task<bool> StreamAsync(Guid id, Func<string, string, long, Stream, CancellationToken, Task> destination, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT file_name, media_type, DATALENGTH(content), content
            FROM dbo.ProductArtifact WHERE product_artifact_id = @Id;
            """;
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleRow, token);
        if (!await reader.ReadAsync(token))
            return false;

        var fileName = reader.GetString(0);
        var contentType = reader.GetString(1);
        var bytes = reader.GetInt64(2);
        await using var content = reader.GetStream(3);
        await destination(fileName, contentType, bytes, content, token);
        return true;
    }
}
