using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Catalogues accepted ENC packages and standalone S-102 datasets without another distributor handoff.</summary>
/// <param name="packages">Resolves the active package by its canonical S-101 source.</param>
/// <param name="enc">Rechecks exact accepted package revisions before queuing registration.</param>
/// <param name="surfaces">Resolves standalone S-102 names against the catalogue.</param>
/// <param name="bathymetry">Rechecks the accepted surface and its validation evidence.</param>
/// <param name="jobs">Recognizes already finalized revisions after retirement of the active package.</param>
/// <param name="authorization">Enforces the additional package access policy for ENC recovery.</param>
[ApiController]
[Authorize("productmanager:manage")]
public sealed class CatalogueController(IEncPackageRepository packages, AcceptedEncPublicationWorkflow enc,
    BathymetricSurfaceService surfaces, AcceptedBathymetricPublicationWorkflow bathymetry, ScheduledJobRepository jobs, IAuthorizationService authorization) : ControllerBase
{
    /// <summary>Catalogues the accepted revision or package in S-128 without redistributing it.</summary>
    /// <param name="datasetName">Canonical S-101 source or standalone S-102 dataset name.</param>
    /// <param name="productSpecification">S-101 for the complete package or S-102 for a standalone surface.</param>
    /// <param name="token">Cancels admission before the queue transaction commits.</param>
    /// <param name="request">Optional observed ENC package ID to guard against a changed build. Omit for S-102.</param>
    /// <returns>HTTP 202 with a new or active job link, 204 for an already catalogued revision, 400 for invalid input, 403 for insufficient access, 404 for an unknown surface or 409 for conflicting work.</returns>
    [HttpPost("catalogue/{datasetName}")]
    public async Task<IActionResult> CatalogueAsync(string datasetName, [FromQuery, Required, SwaggerAllowedValues(ProductSpecificationNames.S101, ProductSpecificationNames.S102)] string productSpecification,
        CancellationToken token, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishPackageRequest? request = null) {
        if (!ProductSpecificationNames.TryParse(productSpecification, out var specification) ||
            specification is not (ProductSpecification.S101 or ProductSpecification.S102))
            return BadRequest("productSpecification must be S-101 or S-102.");

        if (specification == ProductSpecification.S102) {
            if (request is not null || !BathymetricSurfaceService.IsDatasetName(datasetName))
                return BadRequest("Provide a valid standalone S-102 dataset name without a package ID.");
            if (surfaces.ResolveDataset(datasetName) is not { } product) return NotFound();
            if (await bathymetry.CatalogueAsync(product.DatasetName, enqueue: true, token) is Guid id)
                return AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, datasetName = product.DatasetName });
            return await jobs.IsCataloguedAsync(product.DatasetName, ProductSpecification.S102, null, token)
                ? NoContent() : Conflict("The S-102 dataset is not eligible for cataloguing.");
        }

        // Package operations require both access and manage, while standalone recovery requires manage alone.
        if (!(await authorization.AuthorizeAsync(User, "productmanager:access")).Succeeded) return Forbid();
        if (!ScheduledEncWorkflow.ValidName(datasetName) || request?.PackageId == Guid.Empty)
            return BadRequest("Provide a valid S-101 source dataset name and, if supplied, a valid package ID.");
        var package = await packages.GetCurrentForDatasetAsync(datasetName, ProductSpecification.S101, token);
        if (package is null)
            return await jobs.IsCataloguedAsync(datasetName, ProductSpecification.S101, request?.PackageId, token)
                ? NoContent() : Conflict("No matching accepted package was found.");
        if (request?.PackageId is Guid expected && package.Id != expected)
            return Conflict("The selected package build changed or is unavailable.");
        if (await enc.CatalogueAsync(package.SourceDatasetName, package.Id, token) is Guid jobId)
            return AcceptedAtRoute(JobsController.StatusRoute, new { id = jobId }, new { jobId, packageName = package.SourceDatasetName, packageId = package.Id });
        return await jobs.IsCataloguedAsync(package.SourceDatasetName, ProductSpecification.S101, package.Id, token)
            ? NoContent() : Conflict("The selected package is not eligible for cataloguing.");
    }
}
