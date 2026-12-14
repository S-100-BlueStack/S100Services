using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Operations;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Controls the active build of a canonical ENC package.</summary>
/// <param name="packages">Finds the active S-101 package and records rejection acknowledgements.</param>
/// <param name="discard">Retires the exact active candidate pair.</param>
/// <param name="controls">Applies versioned package delivery controls.</param>
/// <param name="clock">Provides UTC timestamps for operator history.</param>
/// <param name="registration">Recovers the exact accepted revisions after terminal registration failure.</param>
[ApiController]
[Route("packages/{packageName}")]
[Authorize("productmanager:access")]
[Authorize("productmanager:manage")]
public sealed class PackagesController(IEncPackageRepository packages, CandidateDiscard discard, EncPackageControls controls, TimeProvider clock, AcceptedEncPublicationWorkflow registration) : ControllerBase
{
    /// <summary>Discards the current package build, or retires it after acknowledging exact rejection evidence.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="request">Optional package precondition and rejected deliveries observed by the operator.</param>
    /// <param name="token">Cancels the transaction before it commits.</param>
    /// <returns>HTTP 204 on success, or HTTP 409 if the build changed or is protected.</returns>
    [HttpPut("discard")]
    public async Task<IActionResult> DiscardAsync(string packageName, CancellationToken token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PackageDiscardRequest? request = null) {
        if (!ScheduledEncWorkflow.ValidName(packageName) || request?.PackageId == Guid.Empty)
            return BadRequest("Provide a valid S-101 package name and, if supplied, a valid package ID.");

        var actor = User.Identity?.Name ?? "Authenticated operator";
        if (request?.RejectedDeliveryIds is { } rejected) {
            if (rejected.Length is < 1 or > 2 || rejected.Any(id => id == Guid.Empty) || rejected.Distinct().Count() != rejected.Length)
                return BadRequest("Provide the exact rejected delivery IDs.");
            // An explicit build ID also lets a client replay an already committed acknowledgement.
            var rejectedPackageId = request.PackageId ??
                (await packages.GetCurrentForDatasetAsync(packageName, ProductSpecification.S101, token))?.Id;
            if (rejectedPackageId is not Guid packageId)
                return Conflict("The selected rejection cannot be retired.");
            var result = await packages.TryAcknowledgeFailureAsync(packageName, packageId, rejected, actor, clock.GetUtcNow().UtcDateTime, token);
            return result.Status is EncPackageFailureAcknowledgementStatus.Acknowledged or EncPackageFailureAcknowledgementStatus.AlreadyAcknowledged
                ? NoContent() : Conflict("The selected rejection cannot be retired.");
        }

        var package = await packages.GetCurrentForDatasetAsync(packageName, ProductSpecification.S101, token);
        if (package is null || request?.PackageId is Guid expectedPackage && package.Id != expectedPackage)
            return Conflict("The selected package build is unavailable or changed.");
        return await discard.DiscardPackageAsync(package.Id, actor, token)
            ? NoContent() : Conflict("The selected package cannot be discarded.");
    }

    /// <summary>Retries exhausted validation without compiling or publishing the selected package.</summary>
    /// <param name="packageName">Canonical S-101 source name.</param>
    /// <param name="token">Cancels the recovery request.</param>
    /// <param name="versions">Checks current mapped bases and transactional eligibility.</param>
    /// <param name="request">Optional observed build precondition.</param>
    /// <returns>HTTP 202 for a queued validation, 400 for invalid input or 409 for stale or protected work.</returns>
    [HttpPost("validation/retry")]
    public async Task<IActionResult> RetryValidationAsync(string packageName, CancellationToken token, [FromServices] EncCatalogueVersionFence versions,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishPackageRequest? request = null) {
        if (!ScheduledEncWorkflow.ValidName(packageName) || request?.PackageId == Guid.Empty) return BadRequest();
        var package = await packages.GetCurrentForDatasetAsync(packageName, ProductSpecification.S101, token);
        if (package is null || request?.PackageId is Guid expected && package.Id != expected)
            return Conflict("The selected package build changed or is unavailable.");
        var jobId = await versions.RecoverValidationAsync(package.SourceDatasetName, package.Id, true, token);
        return jobId is Guid id
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, packageName = package.SourceDatasetName, packageId = package.Id })
            : Conflict("No exhausted validation matches the current S-128 bases and unprotected candidate.");
    }

    /// <summary>Retries failed S-128 registration for the current accepted package, without redistributing any member.</summary>
    /// <param name="packageName">Canonical S-101 package name.</param>
    /// <param name="token">Cancels recovery admission before commit.</param>
    /// <param name="request">Optional observed build precondition.</param>
    /// <returns>HTTP 202 with the new application job, or HTTP 409 when recovery is not safe.</returns>
    [HttpPost("registration/retry")]
    public async Task<IActionResult> RetryRegistrationAsync(string packageName, CancellationToken token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishPackageRequest? request = null) {
        if (!ScheduledEncWorkflow.ValidName(packageName) || request?.PackageId == Guid.Empty)
            return BadRequest("Provide a valid S-101 package name and, if supplied, a valid package ID.");
        var package = await packages.GetCurrentForDatasetAsync(packageName, ProductSpecification.S101, token);
        if (package is null || request?.PackageId is Guid expected && package.Id != expected)
            return Conflict("The selected package build changed or is unavailable.");
        var jobId = await registration.RetryAsync(package.SourceDatasetName, package.Id, token);
        return jobId is Guid id
            ? AcceptedAtRoute(JobsController.StatusRoute, new { id }, new { jobId = id, packageName = package.SourceDatasetName, packageId = package.Id })
            : Conflict("Registration is not eligible for recovery or another operation is active.");
    }

    /// <summary>Places the entire ENC package build on hold, including all its members.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="request">Optional build and control-version preconditions.</param>
    /// <param name="token">Cancels the pause before it commits.</param>
    /// <returns>The new control version, or HTTP 409 when the build cannot be paused.</returns>
    [HttpPut("pause")]
    public Task<IActionResult> PauseAsync(string packageName, CancellationToken token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PackagePauseRequest? request = null) =>
        SetPauseAsync(packageName, request, paused: true, token);

    /// <summary>Releases the hold on the entire ENC package build.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="request">Optional build and control-version preconditions.</param>
    /// <param name="token">Cancels the resume before it commits.</param>
    /// <returns>The new control version, or HTTP 409 when the build cannot be resumed.</returns>
    [HttpDelete("pause")]
    public Task<IActionResult> ResumeAsync(string packageName, CancellationToken token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PackagePauseRequest? request = null) =>
        SetPauseAsync(packageName, request, paused: false, token);

    /// <summary>Applies a package-wide hold change to the exact snapshot and control version.</summary>
    /// <param name="packageName">The S-101 source dataset name identifying the package.</param>
    /// <param name="request">Optional preconditions captured by the caller.</param>
    /// <param name="paused">Whether to pause or resume delivery.</param>
    /// <param name="token">Cancels the update before commit.</param>
    /// <returns>The new control version, or a conflict if the original build or control version changes.</returns>
    private async Task<IActionResult> SetPauseAsync(string packageName, PackagePauseRequest? request, bool paused, CancellationToken token) {
        if (!ScheduledEncWorkflow.ValidName(packageName) || request?.PackageId == Guid.Empty || request?.ExpectedControlVersion is < 0)
            return BadRequest("Provide a valid S-101 package name and valid preconditions when supplied.");

        var package = await packages.GetCurrentForDatasetAsync(packageName, ProductSpecification.S101, token);
        if (package is null || request?.PackageId is Guid expectedPackage && package.Id != expectedPackage)
            return Conflict("The selected package build is unavailable or changed.");
        var expectedVersion = request?.ExpectedControlVersion ?? package.ControlVersion;
        return await controls.SetPausedAsync(package.SourceDatasetName, package.Id, expectedVersion, paused, token) is long controlVersion
            ? Ok(new { PackageId = package.Id, Paused = paused, ControlVersion = controlVersion })
            : Conflict("The selected package changed or can no longer be paused or resumed.");
    }
}

/// <summary>Identifies the package build and any rejection evidence to retire.</summary>
/// <param name="PackageId">The optional active snapshot ID observed by the operator.</param>
/// <param name="RejectedDeliveryIds">The optional exact set of rejected distributor deliveries.</param>
public sealed record PackageDiscardRequest(Guid? PackageId = null, Guid[]? RejectedDeliveryIds = null);

/// <summary>Identifies the package build and control observation used to pause or resume it.</summary>
/// <param name="PackageId">The optional active snapshot ID observed by the operator.</param>
/// <param name="ExpectedControlVersion">The optional last observed delivery control version.</param>
public sealed record PackagePauseRequest(Guid? PackageId = null, long? ExpectedControlVersion = null);
