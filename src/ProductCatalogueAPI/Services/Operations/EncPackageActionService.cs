using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Records;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Locking;
using ProductCatalogueAPI.Services.ValidationEmail;
using ProductCatalogueAPI.Services.Distribution;

namespace ProductCatalogueAPI.Services.Operations;

/// <summary>Exact, server-authoritative package actions; send eligibility is restricted to the configured simulation workflow.</summary>
public interface IEncPackageActionService
{
    bool Enabled { get; }
    /// <summary>Retires an exact failed pair to Idle and records a source cutoff; provider decisions remain immutable.</summary>
    /// <param name="sourceName">S-101 source name.</param>
    /// <param name="packageId">Exact failed snapshot.</param>
    /// <param name="actor">Authenticated operator.</param>
    /// <param name="cancellationToken">Cancels lock acquisition and persistence before commit.</param>
    /// <returns>Committed acknowledgement, stable retry receipt or conflict.</returns>
    Task<EncPackageFailureAcknowledgementResult> AcknowledgeFailureAsync(string sourceName, Guid packageId, Guid[] rejectedDeliveryIds, string actor, CancellationToken cancellationToken = default) =>
        Task.FromResult(new EncPackageFailureAcknowledgementResult(EncPackageFailureAcknowledgementStatus.Conflict));
    /// <summary>Queues both eligible members of the verified current package for simulated delivery.</summary>
    Task<string?> QueueSendAsync(string sourceName, Guid packageId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    Task<EncPackageActionSnapshot?> ReadAsync(string sourceName, CancellationToken cancellationToken = default);
    Task<EncPackagePauseWriteResult> SetPausedAsync(string sourceName, Guid packageId, byte[]? expectedVersion, bool paused, CancellationToken cancellationToken = default);
    Task<string?> QueueDiscardAsync(string sourceName, Guid packageId, CancellationToken cancellationToken = default);
}

public sealed record EncPackageEligibleMember(string Key, string DatasetName);
public sealed record EncPackageActionSnapshot(
    Guid PackageId,
    string SourceDatasetName,
    bool Paused,
    string? ControlVersion,
    bool CanPause,
    bool CanResume,
    bool CanDiscard,
    IReadOnlyList<EncPackageEligibleMember> EligibleMembers,
    string? RestrictionCode)
{
    /// <summary>Server-owned permission to queue generated-response delivery for the current ready members.</summary>
    public bool CanSend { get; init; }
    /// <summary>Whether an operator can retire this failed pair, including a healthy accepted/in-transit sibling.</summary>
    public bool CanAcknowledge { get; init; }
    /// <summary>Exact rejected deliveries to return unchanged when acknowledging this package failure.</summary>
    public Guid[] RejectedDeliveryIds { get; init; } = [];
    /// <summary>The aggregate status of both export members at the time eligibility was read.</summary>
    public EncPackageStatus Status { get; init; }
    /// <summary>UTC creation time of the active shared package snapshot, when recorded.</summary>
    public DateTime? BuiltAtUtc { get; init; }
    /// <summary>The safe package or member diagnostic, when available.</summary>
    public string? ErrorMessage { get; init; }
}

public sealed class EncPackageActionService(
    IEncPackageRepository packages,
    IEncPackageControlRepository controls,
    IProductWorkflowRepository workflows,
    ScheduledPublication publication,
    ScheduledDiscard discard,
    IConfiguration configuration,
    TimeProvider clock, IDatasetLockService? locks = null) : IEncPackageActionService
{
    public bool Enabled => configuration.GetValue<bool>("EncPackageActions:Enabled");

    /// <summary>Reads package actions and presents an active delivery Pause as Hold without changing candidate states.</summary>
    /// <param name="sourceName">The S-101 dataset identifying the active package.</param>
    /// <param name="cancellationToken">Cancels the package, control and candidate reads.</param>
    /// <returns>The current action snapshot, or null when actions or the package control are unavailable.</returns>
    public async Task<EncPackageActionSnapshot?> ReadAsync(string sourceName, CancellationToken cancellationToken = default) {
        if (!Enabled || string.IsNullOrWhiteSpace(sourceName)) return null;
        var name = sourceName.Trim().ToUpperInvariant();
        var active = (await packages.GetActiveAsync([name], cancellationToken, includeSourceYaml: false)).GetValueOrDefault(name);
        if (active is null || !string.Equals(active.SourceDatasetName, name, StringComparison.OrdinalIgnoreCase)) return null;
        var control = await controls.GetForPackageAsync(active.Id, cancellationToken);
        if (control is null || !string.Equals(control.SourceDatasetName, active.SourceDatasetName, StringComparison.OrdinalIgnoreCase)) return null;
        // Use this control read if Pause changed after the package projection was loaded.
        active.IsPaused = control.IsPaused;
        var s101 = await workflows.GetTrackAsync(active.SourceDatasetName, ProductSpecification.S101, cancellationToken);
        var s57 = await workflows.GetTrackAsync(active.S57DatasetName, ProductSpecification.S57, cancellationToken);
        // Missing tracks still produce a readable package snapshot, but no mutation
        // permission. Both the Pause SQL guard and Discard transaction fail closed.
        var tracksReady = EncPackageActionEligibility.CanActOnUnsentPackage(s101, s57);
        var canAct = !active.S101Discarded && !active.S57Discarded && tracksReady;
        var canDiscard = EncPackageActionEligibility.CanDiscard(active, s101, s57);
        var pairReady = !active.IsPaused && !active.S101Discarded && !active.S57Discarded && string.IsNullOrWhiteSpace(active.ErrorMessage) &&
            CanRetainOrSend(s101) && CanRetainOrSend(s57) &&
            (s101?.State == ProductState.ReadyForDistribution || s57?.State == ProductState.ReadyForDistribution);
        IReadOnlyList<EncPackageEligibleMember> eligible = pairReady
            ? [new("s101", active.SourceDatasetName), new("s57", active.S57DatasetName)] : [];
        var restriction = s101 is null || s57 is null ? "MEMBER_TRACK_MISSING" :
            !tracksReady ? "MEMBERS_NOT_READY" : null;
        var rejected = EncPackageFailureRules.CanAcknowledge(active, s101, s57)
            ? await packages.GetCurrentRejectedDeliveryIdsAsync(active.Id, cancellationToken) : [];
        return new(active.Id, active.SourceDatasetName, control.IsPaused,
            control.RowVersion is null ? null : Convert.ToBase64String(control.RowVersion),
            canAct && !control.IsPaused, canAct && control.IsPaused, canDiscard, eligible, restriction) {
            CanSend = SendMode() != SendToIcEncMode.Disabled && pairReady,
            CanAcknowledge = rejected.Length > 0,
            RejectedDeliveryIds = rejected,
            Status = EncPackageStatusResolver.Resolve(active, s57, s101),
            BuiltAtUtc = active.BuiltAtUtc,
            ErrorMessage = EncPackageStatusResolver.GetErrorMessage(active, s57, s101)
        };
    }

    /// <summary>Both modes are server configuration; no frontend build flag grants send permission.</summary>
    private SendToIcEncMode SendMode() {
        var mode = configuration.GetValue<SendToIcEncMode>("SendToIcEnc:Mode");
        if (mode == SendToIcEncMode.Live)
            return mode;
        return mode == SendToIcEncMode.Simulation &&
            configuration.GetValue<ValidationEmailMode>("ValidationEmail:Mode") == ValidationEmailMode.Simulation
            ? mode : SendToIcEncMode.Disabled;
    }

    private static bool CanRetainOrSend(ProductExportTrackRecord? track) =>
        track is { IsManuallyFrozen: false, CandidateEdition: > 0, CandidateUpdate: >= 0 and <= 999,
            State: ProductState.ReadyForDistribution or ProductState.InTransit or ProductState.AcceptedForDistribution };

    /// <inheritdoc/>
    public async Task<string?> QueueSendAsync(string sourceName, Guid packageId, CancellationToken cancellationToken = default) {
        var snapshot = await ReadAsync(sourceName, cancellationToken);
        if (snapshot is null || snapshot.PackageId != packageId || !snapshot.CanSend) return null;
        var members = new List<EncPackageSendMember>();
        foreach (var member in snapshot.EligibleMembers) {
            var specification = member.Key == "s101" ? ProductSpecification.S101 : ProductSpecification.S57;
            var track = await workflows.GetTrackAsync(member.DatasetName, specification, cancellationToken);
            var revision = track is null ? null : await workflows.GetLatestRevisionIdAsync(track.Id, cancellationToken);
            if (!CanRetainOrSend(track) || track is null || track.CandidateEdition is not int edition || track.CandidateUpdate is not int update || revision is null) return null;
            members.Add(new(member.DatasetName, specification, edition, update, revision.Value));
        }
        var mode = SendMode();
        if (members.Count != 2 || mode == SendToIcEncMode.Disabled) return null;
        return (await publication.QueuePairAsync(snapshot.SourceDatasetName, packageId, members.ToArray(), cancellationToken, mode)).ToString("D");
    }

    public async Task<EncPackagePauseWriteResult> SetPausedAsync(string sourceName, Guid packageId, byte[]? expectedVersion, bool paused, CancellationToken cancellationToken = default) {
        if (!Enabled) return new(EncPackagePauseWriteStatus.NotEligible, null);
        var snapshot = await ReadAsync(sourceName, cancellationToken);
        if (snapshot is null || snapshot.PackageId != packageId || (paused ? !snapshot.CanPause : !snapshot.CanResume))
            return new(EncPackagePauseWriteStatus.NotEligible, null);
        return await controls.TrySetPausedAsync(packageId, expectedVersion, paused,
            clock.GetUtcNow().UtcDateTime, cancellationToken, requirePreSend: true);
    }

    /// <inheritdoc/>
    public async Task<EncPackageFailureAcknowledgementResult> AcknowledgeFailureAsync(string sourceName, Guid packageId, Guid[] rejectedDeliveryIds, string actor, CancellationToken cancellationToken = default) {
        if (!Enabled || locks is null || string.IsNullOrWhiteSpace(sourceName) || packageId == Guid.Empty)
            return new(EncPackageFailureAcknowledgementStatus.Conflict);
        var source = sourceName.Trim().ToUpperInvariant();
        await using var sourceLock = await locks.TryAcquireAsync(ProductTrackLockKey.For(source, ProductSpecification.S101), cancellationToken);
        if (sourceLock is null) return new(EncPackageFailureAcknowledgementStatus.Conflict);
        var package = await packages.GetByIdAsync(packageId, cancellationToken);
        if (package is null)
            return await packages.TryAcknowledgeFailureAsync(source, packageId, rejectedDeliveryIds, actor, clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (!string.Equals(package.SourceDatasetName, source, StringComparison.OrdinalIgnoreCase))
            return new(EncPackageFailureAcknowledgementStatus.Conflict);
        await using var memberLock = await locks.TryAcquireAsync(ProductTrackLockKey.For(package.S57DatasetName, ProductSpecification.S57), cancellationToken);
        if (memberLock is null) return new(EncPackageFailureAcknowledgementStatus.Conflict);
        return await packages.TryAcknowledgeFailureAsync(source, packageId, rejectedDeliveryIds, actor, clock.GetUtcNow().UtcDateTime, cancellationToken);
    }

    public async Task<string?> QueueDiscardAsync(string sourceName, Guid packageId, CancellationToken cancellationToken = default) {
        if (!Enabled) return null;
        var snapshot = await ReadAsync(sourceName, cancellationToken);
        if (snapshot is null || snapshot.PackageId != packageId || !snapshot.CanDiscard) return null;
        return (await discard.QueuePackageAsync(packageId, "ENC package operator", cancellationToken)).ToString("D");
    }
}

/// <summary>Pure pre-send rules; SQL transactions repeat the final guards at commit time.</summary>
public static class EncPackageActionEligibility
{
    public static bool CanActOnUnsentPackage(ProductExportTrackRecord? s101, ProductExportTrackRecord? s57) =>
        s101 is not null && s57 is not null && IsPreSendFinal(s101) && IsPreSendFinal(s57);

    public static bool CanDiscard(EncPackage package, ProductExportTrackRecord? s101, ProductExportTrackRecord? s57) =>
        s101 is not null && s57 is not null && s101.State != ProductState.Rejected && s57.State != ProductState.Rejected &&
        (package.S101Discarded ? IsAlreadyDiscarded(s101) : IsPreSendFinal(s101)) &&
        (package.S57Discarded ? IsAlreadyDiscarded(s57) : IsPreSendFinal(s57)) &&
        ((!package.S101Discarded && HasCandidate(s101)) || (!package.S57Discarded && HasCandidate(s57)));

    private static bool IsAlreadyDiscarded(ProductExportTrackRecord track) =>
        !track.IsManuallyFrozen && !track.CandidateEdition.HasValue && !track.CandidateUpdate.HasValue &&
        !track.CandidatePreviousState.HasValue &&
        track.State is (ProductState.Idle or ProductState.ChangesDetected or ProductState.Error or ProductState.Rejected);

    private static bool IsPreSendFinal(ProductExportTrackRecord track) =>
        !track.IsManuallyFrozen && ProductCandidateRecovery.CanDiscard(track.State, track.CandidatePreviousState, track.CandidateEdition, track.CandidateUpdate);

    private static bool HasCandidate(ProductExportTrackRecord track) =>
        track.CandidateEdition.HasValue && track.CandidateUpdate.HasValue ||
        track.State is (ProductState.Error or ProductState.Rejected);
}
