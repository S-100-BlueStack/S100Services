using ProductCatalogueAPI.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Records;
using ProductCatalogueAPI.Services.Operations;

namespace ProductCatalogueAPI.Controllers;

public sealed partial class ProductController
{
    [Authorize("productmanager:access")]
    [HttpGet("packages/{sourceName}/actions")]
    public async Task<IActionResult> GetActions(string sourceName, [FromServices] IEncPackageActionService actions, CancellationToken cancellationToken) {
        if (!actions.Enabled) return StatusCode(503, new { code = "PACKAGE_ACTIONS_DISABLED", message = "ENC package actions are disabled." });
        var snapshot = await actions.ReadAsync(sourceName, cancellationToken);
        // Absence and missing control state share the legacy null read result.
        // Do not infer package absence or grant authorization from this endpoint.
        // The independent AOI/status projection explicitly reports package presence.
        return snapshot is null ? Ok(new { actionsAvailable = false }) : Ok(snapshot);
    }

    [Authorize("productmanager:manage")]
    [HttpPost("packages/{sourceName}/pause")]
    public Task<IActionResult> Pause(string sourceName, [FromBody] EncPackagePauseRequest request, [FromServices] IEncPackageActionService actions, CancellationToken cancellationToken) =>
        SetPause(sourceName, request, true, actions, cancellationToken);

    [Authorize("productmanager:manage")]
    [HttpPost("packages/{sourceName}/resume")]
    public Task<IActionResult> Resume(string sourceName, [FromBody] EncPackagePauseRequest request, [FromServices] IEncPackageActionService actions, CancellationToken cancellationToken) =>
        SetPause(sourceName, request, false, actions, cancellationToken);

    private async Task<IActionResult> SetPause(string sourceName, EncPackagePauseRequest request, bool paused, IEncPackageActionService actions, CancellationToken cancellationToken) {
        if (!actions.Enabled) return StatusCode(503, new { code = "PACKAGE_ACTIONS_DISABLED", message = "ENC package actions are disabled." });
        if (request is null || request.PackageId == Guid.Empty || !TryDecodeVersion(request.ExpectedControlVersion, out var token))
            return BadRequest(new { code = "PACKAGE_ACTION_INVALID", message = "A current package and control version are required." });
        var result = await actions.SetPausedAsync(sourceName, request.PackageId, token, paused, cancellationToken);
        return result.Status switch {
            EncPackagePauseWriteStatus.Changed or EncPackagePauseWriteStatus.Unchanged => Ok(new {
                packageId = result.State!.PackageId, paused = result.State.IsPaused,
                controlVersion = result.State.RowVersion is null ? null : Convert.ToBase64String(result.State.RowVersion)
            }),
            EncPackagePauseWriteStatus.SnapshotNotFound => Conflict(new { code = "PACKAGE_REPLACED", message = "The package was replaced. Refresh before retrying." }),
            EncPackagePauseWriteStatus.VersionConflict => Conflict(new { code = "PACKAGE_VERSION_CONFLICT", message = "The Pause state changed. Refresh before retrying." }),
            _ => Conflict(new { code = "PACKAGE_ACTION_UNAVAILABLE", message = "The package is not eligible for this action." })
        };
    }

    private static bool TryDecodeVersion(string? token, out byte[]? version) {
        version = null;
        if (token is null) return true; // No control row was persisted yet.
        try {
            var bytes = Convert.FromBase64String(token);
            if (bytes.Length != 8) return false;
            version = bytes;
            return true;
        }
        catch (FormatException) { return false; }
    }
}
