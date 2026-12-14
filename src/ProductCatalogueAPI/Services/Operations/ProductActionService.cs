using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Options;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace ProductCatalogueAPI.Services.Operations;

/// <summary>Evaluates operator actions from current workflow observations and endpoint permissions.</summary>
public sealed class ProductActionService(IAuthorizationService authorization, IOptionsMonitor<SendToIcEncOptions> distribution, ProductCatalogueAPI.Data.Repositories.IEncPackageRepository packages)
{
    /// <summary>Captures the permissions for one request; publication additionally requires the configured mode and live operator key.</summary>
    public async Task<ActionPermissions> PermissionsAsync(ClaimsPrincipal user, string? operatorKey) {
        var manage = (await authorization.AuthorizeAsync(user, "productmanager:manage")).Succeeded;
        var distribute = (await authorization.AuthorizeAsync(user, "productmanager:distribute")).Succeeded;
        return new(manage, distribute && PublicationAccess(distribution.CurrentValue, operatorKey),
            distribute && PublicationAccess(distribution.Get(SendToIcEncOptions.BathymetricSectionName), operatorKey));
    }

    /// <summary>Checks the extra live publication credential without exposing the configured secret.</summary>
    public static bool PublicationAccess(SendToIcEncOptions settings, string? key) => settings.Mode == SendToIcEncMode.Simulation ||
        settings.Mode == SendToIcEncMode.Live && !string.IsNullOrEmpty(settings.OperatorKey) && !string.IsNullOrEmpty(key) &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(settings.OperatorKey)), SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>Returns package commands and separate rejection preconditions for the exact active build.</summary>
    public async Task<(ProductAction[] Actions, PackageControlResponse Control)> PackageAsync(EncPackage package, ProductExportTrackRecord? s101,
        ProductExportTrackRecord? s57, ActionPermissions permissions, CancellationToken token) {
        var actions = PackageActions(package, s101, s57, permissions).ToList();
        var rejected = actions.Contains(ProductAction.Acknowledge) ? await packages.GetCurrentRejectedDeliveryIdsAsync(package.Id, token) : [];
        if (rejected.Length == 0 || rejected.Length != (s101?.State == ProductState.Rejected ? 1 : 0) + (s57?.State == ProductState.Rejected ? 1 : 0)) actions.Remove(ProductAction.Acknowledge);
        return (actions.ToArray(), new(package.Id, package.IsPaused, package.ControlVersion, rejected));
    }

    /// <summary>Evaluates package-level commands; a single-member ENC package is not a bathymetric dataset.</summary>
    public static ProductAction[] PackageActions(EncPackage package, ProductExportTrackRecord? s101, ProductExportTrackRecord? s57, ActionPermissions permissions) {
        if (s101 is null || !Matches(s101, package.SourceDatasetName, ProductSpecification.S101) ||
            (package.S57DatasetName is null ? s57 is not null : s57 is null || !Matches(s57, package.S57DatasetName, ProductSpecification.S57))) return [];
        var members = s57 is null ? new[] { s101 } : new[] { s101, s57 };
        if (members.Any(t => t.HasActiveWork)) return [];
        var actions = new List<ProductAction>();
        if (permissions.Manage) {
            if (s57 is not null && !package.S101Discarded && !package.S57Discarded && members.All(CanPauseMember))
                actions.Add(package.IsPaused ? ProductAction.Resume : ProductAction.Pause);
            if (members.All(t => t.State != ProductState.Rejected && CanDiscardPackageMember(t, t.ProductSpecification == ProductSpecification.S101 ? package.S101Discarded : package.S57Discarded)) && (!package.S101Discarded || s57 is not null && !package.S57Discarded))
                actions.Add(ProductAction.Discard);
            if (EncPackageFailureRules.CanAcknowledge(package, s101, s57)) actions.Add(ProductAction.Acknowledge);
        }
        if (permissions.PublishEnc && PackageAllowsPublication(package) && members.All(CanPublishMember)) actions.Add(ProductAction.Publish);
        return actions.ToArray();
    }

    /// <summary>Evaluates commands scoped to a dataset rather than its enclosing package.</summary>
    public static ProductAction[] DatasetActions(ProductSpecification specification, ProductExportTrackRecord? track, bool inPackage,
        bool packagePaused, bool peerBlocked, ActionPermissions permissions, bool hasPublishedVersion = true) {
        if (specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102)) return [];
        var actions = new List<ProductAction>();
        if (permissions.Manage) {
            if (track?.IsManuallyFrozen == true) return track.HasLiveExecutionLease ? [] : [ProductAction.Release];
            if (!packagePaused && (track is null ? hasPublishedVersion && !peerBlocked : CanHold(track) && (!peerBlocked || track.HasActiveWork && !track.HasBlockingHoldWork))) actions.Add(ProductAction.Hold);
            if (track?.HasActiveWork == true || peerBlocked) return actions.ToArray();
            if (!inPackage && track is not null && CanDiscardMember(track) && track.LatestRevisionId.HasValue) actions.Add(ProductAction.Discard);
        }
        if (specification == ProductSpecification.S102 && !inPackage && permissions.PublishBathymetry && track is not null && CanPublishMember(track))
            actions.Add(ProductAction.Publish);
        return actions.ToArray();
    }

    /// <summary>Checks whether a package is eligible for publication before inspecting its exact revisions.</summary>
    public static bool PackageAllowsPublication(EncPackage package) => !package.IsPaused && !package.S101Discarded && !package.S57Discarded && string.IsNullOrWhiteSpace(package.ErrorMessage);

    /// <summary>Checks the shared pre-send state and candidate requirements.</summary>
    public static bool CanPublishMember(ProductExportTrackRecord track) => !track.IsManuallyFrozen && !track.HasActiveWork && !track.HasProtectedDelivery &&
        track.State == ProductState.ReadyForDistribution && track.CandidateEdition > 0 && track.CandidateUpdate is >= 0 and <= 999 &&
        (track.ProductSpecification != ProductSpecification.S102 || track.CandidateUpdate == 0) && track.LatestRevisionId.HasValue && track.HasExchangeSet;

    /// <summary>Restricts new holds to stable workflow states; active work is checked independently.</summary>
    public static bool CanHold(ProductExportTrackRecord track) => !track.HasBlockingHoldWork &&
        (HoldStates.Contains(track.State) || (track.ProductSpecification is ProductSpecification.S101 or ProductSpecification.S57 && InterruptibleHoldStates.Contains(track.State)));

    /// <summary>ENC compiler and validator reservations support deliberate interruption by an independent hold.</summary>
    internal static readonly ProductState[] InterruptibleHoldStates = [ProductState.Exporting, ProductState.Validating];

    /// <summary>States eligible for a new independent hold, used by the SQL mutation as well.</summary>
    internal static readonly ProductState[] HoldStates = [ProductState.Idle, ProductState.Exported, ProductState.ReadyForDistribution,
        ProductState.Error, ProductState.Rejected, ProductState.Published, ProductState.Cancelled];

    /// <summary>Checks the pre-send member states that permit pausing or resuming delivery.</summary>
    public static bool CanPauseMember(ProductExportTrackRecord track) => !track.IsManuallyFrozen && !track.HasActiveWork && PauseStates.Contains(track.State);

    /// <summary>States used by both the package projection and its transactional control mutation.</summary>
    internal static readonly ProductState[] PauseStates = [ProductState.ReadyForDistribution, ProductState.Error, ProductState.Rejected];

    /// <summary>Checks candidate recovery and delivery protection before operator discard.</summary>
    public static bool CanDiscardMember(ProductExportTrackRecord track) => !track.IsManuallyFrozen && !track.HasActiveWork && !track.HasProtectedDiscardDelivery &&
        ProductCandidateRecovery.CanDiscard(track.State, track.CandidatePreviousState, track.CandidateEdition, track.CandidateUpdate);

    private static bool CanDiscardPackageMember(ProductExportTrackRecord track, bool discarded) => discarded
        ? !track.IsManuallyFrozen && !track.HasActiveWork && track.CandidateEdition is null && track.CandidateUpdate is null && track.CandidatePreviousState is null && track.State is ProductState.Idle or ProductState.Error
        : CanDiscardMember(track);

    /// <summary>Whether a peer is processing work which conflicts with a new dataset command.</summary>
    public static bool PeerBlocked(ProductExportTrackRecord? track) => track is not null && (track.HasActiveWork || track.State is
        ProductState.ChangesDetected or ProductState.Exporting or ProductState.Validating or ProductState.InTransit or ProductState.AcceptedForDistribution);

    private static bool Matches(ProductExportTrackRecord track, string name, ProductSpecification specification) =>
        track.ProductSpecification == specification && string.Equals(track.DatasetName, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Endpoint authorization and publication credential checks for a single request.</summary>
public readonly record struct ActionPermissions(bool Manage, bool PublishEnc, bool PublishBathymetry);
