using ProductCatalogueAPI.Services.Scheduling;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Distribution;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace ProductCatalogueAPI.Controllers;

public sealed partial class ExportController
{
    /// <summary>Reserves exports for a batch of changed bathymetric datasets.</summary>
    /// <param name="request">Canonical dataset names and a stable producer-generated export identifier.</param>
    /// <param name="cancellationToken">Cancels acquisition of the batch.</param>
    /// <returns>Current export states, or a problem response if any dataset cannot be locked.</returns>
    [Authorize("productmanager:producer")]
    [HttpPost("bathymetric/changes")]
    [ProducesResponseType(typeof(ApiResponse<ExternalProductExportResponse[]>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReportChanges([FromBody] BathymetricChangeReport request, [FromServices] BathymetricSurfaceService catalogue, [FromServices] ProductExternalExportRepository repository, CancellationToken cancellationToken) {
        if (request.ExportId == Guid.Empty)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A non-empty exportId is required.");

        var products = new Dictionary<string, (string DatasetName, int PublishedEdition, int PublishedUpdate)>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in request.DatasetNames) {
            if (!BathymetricSurfaceService.IsDatasetName(input))
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Use a dataset name of at most 64 characters with ASCII letters, digits, underscores or hyphens, and an optional .H5 extension.");

            if (await catalogue.ReadPublishedVersionAsync(input, cancellationToken) is not { } product)
                return Problem(statusCode: StatusCodes.Status404NotFound, title: "Bathymetric dataset not found.", detail: input);
            products.TryAdd(product.DatasetName, (product.DatasetName, product.Edition!.Value, product.Update!.Value));
        }

        var ordered = products.Values.OrderBy(product => product.DatasetName, StringComparer.OrdinalIgnoreCase).ToArray();
        var exports = await repository.StartAsync(ordered, request.ExportId, BathymetricSurfaceService.Specification,
            ExportEngineKind.Hdf5, User.Identity?.Name, cancellationToken);
        return exports is null
            ? Problem(statusCode: StatusCodes.Status409Conflict, title: "A dataset has a conflicting export or delivery lock.")
            : Ok(new ApiResponse<ExternalProductExportResponse[]> { Data = exports, TotalHits = exports.Length });
    }

    /// <summary>Completes the exact reserved export and stores the producer's exchange set and validation evidence.</summary>
    /// <param name="datasetName">Bathymetric dataset name from the change report.</param>
    /// <param name="exportId">Identifier of the reserved export.</param>
    /// <param name="completion">Producer's validation result and optional diagnostic, with a ZIP required on success.</param>
    /// <param name="cancellationToken">Cancels file reads and persistence.</param>
    /// <returns>The updated export, or a problem response when the output is invalid or the export reservation is stale.</returns>
    [Authorize("productmanager:producer")]
    [HttpPost("bathymetric/{datasetName}/exports/{exportId:guid}/complete")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(BathymetricUploadLimits.RequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = BathymetricUploadLimits.RequestBytes)]
    [ProducesResponseType(typeof(ApiResponse<ExternalProductExportResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompleteExport(string datasetName, Guid exportId, [FromForm] BathymetricExportCompletion completion, [FromServices] BathymetricSurfaceService catalogue, [FromServices] ProductExternalExportRepository repository, CancellationToken cancellationToken) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || exportId == Guid.Empty || completion.ValidationPassed is not bool passed)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A dataset name, export identifier and validation result are required.");

        if (passed && completion.ExchangeSet is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A successful export must include an exchange-set ZIP.");

        byte[]? exchangeSet;
        byte[]? artifact;
        int? edition = null;
        try {
            exchangeSet = await ReadFileAsync(completion.ExchangeSet, ".zip", BathymetricUploadLimits.ExchangeSetBytes, cancellationToken);
            artifact = await ReadFileAsync(completion.ValidationArtifact, ".vld", BathymetricUploadLimits.ValidationArtifactBytes, cancellationToken);
            if (passed) {
                using var stream = new MemoryStream(exchangeSet!, writable: false);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                edition = await BathymetricExchangeSet.ReadEditionAsync(zip, datasetName, cancellationToken);
            }
        }
        catch (InvalidDataException exception) {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Export output is invalid.", detail: exception.Message);
        }
        catch (XmlException) {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The exchange catalogue is invalid XML.");
        }

        var published = await catalogue.ReadPublishedVersionAsync(datasetName, cancellationToken);
        if (published is null)
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The reserved dataset is absent or renamed in S-128.");

        var result = await repository.CompleteAsync(published.DatasetName, BathymetricSurfaceService.Specification, exportId,
            published.Edition!.Value, published.Update!.Value, passed, edition, exchangeSet,
            artifact, User.Identity?.Name, cancellationToken);
        return result is null
            ? Problem(statusCode: StatusCodes.Status409Conflict, title: "Export ID, edition or output conflicts with the current dataset export.")
            : Ok(new ApiResponse<ExternalProductExportResponse> { Data = result });
    }

    /// <summary>Closes an exact unsent reservation after confirming its published version or catalogue identity changed.</summary>
    [Authorize("productmanager:manage")]
    [HttpPost("bathymetric/{datasetName}/exports/{exportId:guid}/retire-stale")]
    public async Task<IActionResult> RetireStaleExport(string datasetName, Guid exportId, [FromServices] BathymetricSurfaceService catalogue, [FromServices] ProductExternalExportRepository repository, CancellationToken cancellationToken) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || exportId == Guid.Empty)
            return BadRequest();

        var published = await catalogue.ReadPublishedVersionAsync(datasetName, cancellationToken);
        var changed = await repository.RetireStaleAsync(datasetName, BathymetricSurfaceService.Specification, exportId,
            published?.Edition, published?.Update, User.Identity?.Name, cancellationToken);
        return changed ? NoContent() : Conflict();
    }

    /// <summary>Abandons an exact unsent reservation so an interrupted producer can reserve a new export.</summary>
    [Authorize("productmanager:manage")]
    [HttpPost("bathymetric/{datasetName}/exports/{exportId:guid}/abandon")]
    public async Task<IActionResult> AbandonBathymetricExport(string datasetName, Guid exportId,
        [FromServices] ProductExternalExportRepository repository, CancellationToken token) {
        if (!BathymetricSurfaceService.IsDatasetName(datasetName) || exportId == Guid.Empty)
            return BadRequest();
        return await repository.AbandonAsync(datasetName, BathymetricSurfaceService.Specification,
            exportId, User.Identity?.Name, token) ? NoContent() : Conflict();
    }

    private static async Task<byte[]?> ReadFileAsync(IFormFile? file, string extension, int limit, CancellationToken token) {
        if (file is null)
            return null;
        if (file.Length <= 0 || file.Length > limit || !file.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a non-empty {extension} file no larger than {limit} bytes.");

        var content = new byte[(int)file.Length];
        using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(content, token);
        return content;
    }
}
