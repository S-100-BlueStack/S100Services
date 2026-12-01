using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Artifacts;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Lists and downloads ProductCatalogue artifacts by immutable identity.</summary>
/// <param name="query">Queries metadata and streams stored artifact bytes.</param>
[ApiController]
[Authorize("productmanager:manage")]
[Route("artifact")]
public sealed class ArtifactController(ProductArtifactQuery query) : ControllerBase
{
    /// <summary>Lists artifacts for one exact product or revision.</summary>
    /// <param name="productId">Optional product scope.</param>
    /// <param name="revisionId">Optional revision scope.</param>
    /// <param name="offset">Number of ordered items to skip.</param>
    /// <param name="limit">Maximum items to return, between 1 and 100.</param>
    /// <param name="token">Cancels the query.</param>
    /// <returns>A page of matching metadata, or HTTP 400 for invalid filters.</returns>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ArtifactMetadata>>> List(Guid? productId, Guid? revisionId,
        CancellationToken token, int offset = 0, int limit = 50) {
        if ((productId is null && revisionId is null) || productId == Guid.Empty || revisionId == Guid.Empty ||
            offset < 0 || limit is < 1 or > 100)
            return BadRequest("Provide a product or revision identifier and a valid page.");

        return Ok(await query.ListAsync(productId, revisionId, offset, limit, token));
    }

    /// <summary>Gets metadata for an exact artifact.</summary>
    /// <param name="id">Stable artifact identifier.</param>
    /// <param name="token">Cancels the query.</param>
    /// <returns>The metadata or HTTP 404.</returns>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ArtifactMetadata>> Get(Guid id, CancellationToken token) {
        var artifact = await query.GetAsync(id, token);
        return artifact is null ? NotFound() : Ok(artifact);
    }

    /// <summary>Downloads immutable content by artifact identifier.</summary>
    /// <param name="id">Stable artifact identifier.</param>
    /// <param name="token">Cancels the stream if the caller disconnects.</param>
    /// <returns>The stream response or HTTP 404.</returns>
    [HttpGet("{id:guid}/download")]
    public async Task<IActionResult> Download(Guid id, CancellationToken token) {
        var found = await query.StreamAsync(id, async (fileName, contentType, bytes, stream, cancellationToken) => {
            var name = Path.GetFileName(fileName.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
                name = $"{id:D}.bin";

            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(name);
            Response.GetTypedHeaders().ContentDisposition = disposition;
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
                ? mediaType.ToString() : "application/octet-stream";
            Response.ContentLength = bytes;
            await stream.CopyToAsync(Response.Body, cancellationToken);
        }, token);
        return found ? new EmptyResult() : NotFound();
    }
}
