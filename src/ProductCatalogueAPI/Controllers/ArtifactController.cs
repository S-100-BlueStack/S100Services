using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Export;
using System.Security.Cryptography;
using System.Diagnostics;
using S100FC.S128.FeatureTypes;
using static ProductCatalogueAPI.Contracts.ResponseTypes;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Artifacts;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Lists and downloads ProductCatalogue artifacts by immutable identity.</summary>
/// <param name="query">Queries metadata and streams stored artifact bytes.</param>
[ApiController]
[Authorize("productmanager:access")]
[Route("artifact")]
public sealed class ArtifactController(ProductArtifactQuery query) : ControllerBase
{
    internal const string DownloadRoute = "DownloadProductArtifact";

    /// <summary>Gets the validation artifacts for the selected bathymetric product or ENC pair.</summary>
    /// <param name="name">The name of the dataset.</param>
    /// <param name="catalogue">Resolves the authoritative dataset and its mapped peers.</param>
    /// <param name="workflows">Reads immutable validation artifact history.</param>
    /// <param name="cancellationToken">The request cancellation token.</param>
    /// <param name="productSpecification">Optional exact specification of the dataset.</param>
    /// <returns>All validation artifacts, including artifacts from previous candidate revisions.</returns>
    [ProducesResponseType(typeof(ApiResponse<ProductArtifactHistoryResponse[]>), StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound, "application/json")]
    [HttpGet("{name}/history", Name = "GetValidationArtifactHistory")]
    public async Task<IActionResult> GetValidationArtifactHistory(string name, [FromServices] IS128Catalogue catalogue, [FromServices] IProductWorkflowRepository workflows, CancellationToken cancellationToken,
        [FromQuery, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101, ProductSpecificationNames.S102, ProductSpecificationNames.S122)] string? productSpecification = null)
    {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var selectedSpecification))
            return BadRequest("Invalid productSpecification.");
        var sw = Stopwatch.StartNew();
        var response = new ApiResponse<ProductArtifactHistoryResponse[]>();
        var electronicProduct = selectedSpecification is ProductSpecification selected
            ? ExportProductResolver.ReadExact(catalogue, name, selected) : catalogue.ElectronicProduct(name);

        if (electronicProduct is null)
        {
            response.Success = false;
            response.Message = $"No electronic product with name '{name}' was found.";
            response.DurationMs = sw.ElapsedMilliseconds;
            return NotFound(response);
        }

        var tracks = ProductSpecificationNames.TryParse(electronicProduct.productSpecification?.name, out var actual, fromCatalogue: true) &&
            actual is ProductSpecification.S102 or ProductSpecification.S122
            ? (await workflows.GetTracksAsync(electronicProduct.datasetName!, cancellationToken))
                .Where(track => track.ProductSpecification == actual).ToArray()
            : await GetRelatedEncTracksAsync(catalogue, workflows, electronicProduct, cancellationToken);
        var artifacts = new List<ProductArtifactHistoryResponse>();
        foreach (var track in tracks)
        {
            var trackArtifacts = await workflows.GetValidationArtifactHistoryAsync(track.Id, cancellationToken);
            artifacts.AddRange(trackArtifacts.Select(artifact => new ProductArtifactHistoryResponse(
                artifact.Id,
                artifact.TrackId,
                artifact.RevisionId,
                track.DatasetName,
                ProductSpecificationNames.Format(track.ProductSpecification),
                artifact.Kind.ToString(),
                artifact.FileName,
                artifact.MediaType,
                artifact.CreatedAtUtc,
                Url.RouteUrl(ArtifactController.DownloadRoute, new { id = artifact.Id }) ?? $"/artifact/{artifact.Id:D}/download")));
        }

        response.Data = [.. artifacts.OrderByDescending(artifact => artifact.CreatedAtUtc)];
        response.TotalHits = artifacts.Count;
        response.DurationMs = sw.ElapsedMilliseconds;
        return Ok(response);
    }

    /// <summary>Loads historical ENC tracks without filtering out retired revisions.</summary>
    /// <param name="catalogue">Reads related ENC identities.</param>
    /// <param name="workflows">Loads the tracks for the related names.</param>
    /// <param name="electronicProduct">The resolved catalogue product.</param>
    /// <param name="cancellationToken">Cancels repository reads.</param>
    /// <returns>Distinct S-57 and S-101 tracks, including inactive candidates.</returns>
    private static async Task<IReadOnlyList<ProductExportTrackRecord>> GetRelatedEncTracksAsync(IS128Catalogue catalogue, IProductWorkflowRepository workflows, ElectronicProduct electronicProduct, CancellationToken cancellationToken)
    {
        var tracks = new List<ProductExportTrackRecord>();
        foreach (var relatedDatasetName in RelatedProductDatasets.GetRelatedDatasetNames(catalogue, electronicProduct))
            tracks.AddRange(await workflows.GetTracksAsync(relatedDatasetName, cancellationToken));

        // Report history must retain stored files even after a candidate is cleared.
        return [.. tracks
            .DistinctBy(track => track.Id)
            .Where(track => track.ProductSpecification is ProductSpecification.S57 or ProductSpecification.S101)
            .OrderBy(track => track.ProductSpecification)];
    }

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
    /// <summary>Adds one bounded supporting file to the dataset's current unsent candidate.</summary>
    /// <param name="productSpecification">The workflow specification of the dataset.</param>
    /// <param name="datasetName">The exact dataset name in S-128.</param>
    /// <param name="file">The supporting file to store.</param>
    /// <param name="digest">The declared SHA-256 digest in hexadecimal.</param>
    /// <param name="catalogue">Resolves the exact dataset.</param>
    /// <param name="workflows">Reads the owning track and the current candidate.</param>
    /// <param name="token">Cancels reading or storing the file.</param>
    /// <returns>HTTP 201 with artifact metadata, or HTTP 409 when the current candidate cannot accept files.</returns>
    [Authorize("productmanager:manage")]
    [HttpPost("~/datasets/{datasetName}/artifacts/supporting-file")]
    [RequestSizeLimit(9 * 1024 * 1024)]
    public async Task<IActionResult> AddSupportingFile([FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S57, ProductSpecificationNames.S101,
        ProductSpecificationNames.S102)] string productSpecification, string datasetName, IFormFile file,
        [FromHeader(Name = "X-Content-SHA256")] string digest, [FromServices] IS128Catalogue catalogue,
        [FromServices] IProductWorkflowRepository workflows, CancellationToken token) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
            specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102) ||
            !BathymetricSurfaceService.IsDatasetName(datasetName))
            return BadRequest("Provide a valid dataset identity.");

        if (file.Length is < 1 or > 8 * 1024 * 1024 ||
            file.FileName.Length is < 1 or > 200 || file.FileName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')) ||
            file.FileName is "." or ".." || digest.Length != 64 || digest.Any(c => !char.IsAsciiHexDigit(c)))
            return BadRequest("Provide a safe filename, file bytes and a SHA-256 digest.");

        if (!catalogue.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (ExportProductResolver.Resolve(catalogue, datasetName, specification.Value) is not { } product)
            return NotFound();

        var track = await workflows.GetTrackAsync(product.DatasetName, product.ProductSpecification, token);
        if (track is not { State: ProductState.ReadyForDistribution or ProductState.Error, CandidateEdition: not null, CandidateUpdate: not null } ||
            await workflows.GetLatestRevisionIdAsync(track.Id, token) is not Guid revisionId)
            return Conflict("The current dataset candidate cannot accept a supporting file.");

        byte[] hash;
        await using (var stream = file.OpenReadStream())
            hash = await SHA256.HashDataAsync(stream, token);
        if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(digest)))
            return BadRequest("The uploaded bytes do not match the digest.");

        await using var content = file.OpenReadStream();
        var id = await query.AddSupportingFileAsync(revisionId, file.FileName, content, hash, token);
        return id is Guid artifact ? CreatedAtAction(nameof(Get), new { id = artifact }, await query.GetAsync(artifact, token))
            : Conflict("The current dataset candidate changed or can no longer accept a supporting file.");
    }

    /// <summary>Removes an operator supporting file while its exact revision is still current and unsent.</summary>
    [Authorize("productmanager:manage")]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> RemoveSupportingFile(Guid id, CancellationToken token) =>
        await query.RemoveSupportingFileAsync(id, token) ? NoContent() : Conflict("The artifact is immutable or unavailable.");
}
