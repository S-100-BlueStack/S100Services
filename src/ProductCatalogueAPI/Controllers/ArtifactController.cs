using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Contracts;
using System.Security.Cryptography;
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
    internal const string DownloadRoute = "DownloadProductArtifact";

    /// <summary>Lists artifacts for one exact product or revision.</summary>
    /// <param name="productId">Optional product scope.</param>
    /// <param name="revisionId">Optional revision scope.</param>
    /// <param name="offset">Number of ordered items to skip.</param>
    /// <param name="limit">Maximum items to return, between 1 and 100.</param>
    /// <param name="token">Cancels the query.</param>
    /// <param name="productSpecification">Optional exact specification filter for the product's artifact tracks.</param>
    /// <returns>A page of matching metadata, or HTTP 400 for invalid filters.</returns>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ArtifactMetadata>>> List(Guid? productId, Guid? revisionId,
        CancellationToken token, int offset = 0, int limit = 50, [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null) {
        if ((productId is null && revisionId is null) || productId == Guid.Empty || revisionId == Guid.Empty ||
            offset < 0 || limit is < 1 or > 100)
            return BadRequest("Provide a product or revision identifier and a valid page.");

        if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
            return BadRequest("Invalid productSpecification.");
        return Ok(await query.ListAsync(productId, revisionId, offset, limit, token, selectedSpecification));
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
    [HttpGet("{id:guid}/download", Name = DownloadRoute)]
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
    /// <summary>Adds one bounded supporting file to an unsent candidate, verifying its declared SHA-256 digest.</summary>
    [HttpPost("{revisionId:guid}/supporting-file")]
    [RequestSizeLimit(9 * 1024 * 1024)]
    public async Task<IActionResult> AddSupportingFile(Guid revisionId, IFormFile file,
        [FromHeader(Name = "X-Content-SHA256")] string digest, CancellationToken token) {
        if (revisionId == Guid.Empty || file.Length is < 1 or > 8 * 1024 * 1024 ||
            file.FileName.Length is < 1 or > 200 || file.FileName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')) ||
            file.FileName is "." or ".." || digest.Length != 64 || digest.Any(c => !char.IsAsciiHexDigit(c)))
            return BadRequest("Provide a safe filename, file bytes and a SHA-256 digest.");

        byte[] hash;
        await using (var stream = file.OpenReadStream())
            hash = await SHA256.HashDataAsync(stream, token);
        if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(digest)))
            return BadRequest("The uploaded bytes do not match the digest.");

        await using var content = file.OpenReadStream();
        var id = await query.AddSupportingFileAsync(revisionId, file.FileName, content, hash, token);
        return id is Guid artifact ? CreatedAtAction(nameof(Get), new { id = artifact }, await query.GetAsync(artifact, token))
            : Conflict("The selected revision cannot accept a supporting file.");
    }

    /// <summary>Removes an operator supporting file while its exact revision is still current and unsent.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> RemoveSupportingFile(Guid id, CancellationToken token) =>
        await query.RemoveSupportingFileAsync(id, token) ? NoContent() : Conflict("The artifact is immutable or unavailable.");
}
