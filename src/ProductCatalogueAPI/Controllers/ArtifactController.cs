using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Services.Artifacts;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Read immutable files across active and historical candidates.</summary>
[ApiController, Authorize("productmanager:access")]
public sealed class ArtifactController(ArtifactService artifacts) : ControllerBase
{
    /// <summary>List files with their exact candidate and digest.</summary>
    [HttpGet("products/{datasetName}/artifacts")]
    public Task<CandidateArtifact[]> History(string datasetName, CancellationToken token) => artifacts.ListAsync(datasetName, token);

    /// <summary>Validate the stored digest before returning an attachment.</summary>
    [HttpGet("artifacts/{artifactId:guid}/download")]
    public async Task<IActionResult> Download(Guid artifactId, CancellationToken token) {
        var file = await artifacts.DownloadAsync(artifactId, token);
        if (file == null) return NotFound();
        Response.Headers["X-Content-SHA256"] = file.Sha256;
        return File(file.Content, "application/octet-stream", file.FileName);
    }

    /// <summary>Attach a digest-verified operator file to the current, unsent candidate.</summary>
    [HttpPost("products/{datasetName}/artifacts/supporting-file"), Authorize("productmanager:manage"), RequestSizeLimit(9 * 1024 * 1024)]
    public async Task<IActionResult> Add(string datasetName, IFormFile file, [FromHeader(Name = "X-Content-SHA256")] string digest, CancellationToken token) {
        if (file.Length is < 1 or > 8388608 || !JobUpload.SafeName(file.FileName)) return BadRequest();
        var bytes = new byte[(int)file.Length];
        await using var input = file.OpenReadStream();
        await input.ReadExactlyAsync(bytes, token);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), digest, StringComparison.OrdinalIgnoreCase)) return BadRequest();
        var artifactId = await artifacts.ChangeSupportingFileAsync(datasetName, User.FindFirstValue(ClaimTypes.PrimarySid) ?? User.Identity?.Name ?? throw new UnauthorizedAccessException(), null, file.FileName, bytes, token);
        return Created($"/artifacts/{artifactId}/download", new { artifactId });
    }

    /// <summary>Remove only an operator attachment from an unsent, current candidate.</summary>
    [HttpDelete("products/{datasetName}/artifacts/{artifactId:guid}"), Authorize("productmanager:manage")]
    public async Task<IActionResult> Remove(string datasetName, Guid artifactId, CancellationToken token) {
        await artifacts.ChangeSupportingFileAsync(datasetName, User.FindFirstValue(ClaimTypes.PrimarySid) ?? User.Identity?.Name ?? throw new UnauthorizedAccessException(), artifactId, null, null, token);
        return NoContent();
    }
}