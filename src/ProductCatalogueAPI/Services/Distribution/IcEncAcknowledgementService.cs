using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Outcome in an independently verified IC-ENC notice.</summary>
public enum IcEncDecision { Accepted, Rejected }

/// <summary>Records which adapter supplied a notice; email ingestion is the intended primary adapter.</summary>
public enum IcEncAcknowledgementSource {
    /// <summary>A verified provider mailbox notice.</summary>
    Email,
    /// <summary>An authenticated operator's verified external notice.</summary>
    Manual,
    /// <summary>A synthetic acceptance of a persisted development-only simulated delivery.</summary>
    Simulation
}

/// <summary>
/// One normalized notice for an exact product/version. A future email job supplies Email and a stable
/// source event ID; the Swagger fallback supplies Manual. Neither adapter can choose a revision ID.
/// </summary>
public sealed record IcEncAcknowledgement(string DatasetName, ProductSpecification Specification, int Edition, int Update,
    IcEncDecision Decision, string NoticeReference, IcEncAcknowledgementSource Source, string? SourceEventId = null,
    string? Reason = null, Guid? DeliveryId = null, string? VerifiedBy = null);

/// <summary>Returns the matched delivery and whether this acknowledgement made the package publishable.</summary>
public sealed record IcEncAcknowledgementResult(Guid DeliveryId, Guid? PackageId, bool ReadyForFinalization, bool AlreadyRecorded)
{
    /// <summary>Gets the owning package's S-101 source name for diagnostics, including notices for its S-57 member.</summary>
    public string? PackageName { get; init; }

    /// <summary>Job queued atomically when the final required delivery is accepted.</summary>
    public Guid? ApplicationJobId { get; init; }
}

/// <summary>Validates distributor evidence before committing the exact delivery decision.</summary>
public sealed class IcEncAcknowledgementService(IEncPackageAcknowledgementRepository repository,
    TimeProvider clock, ILogger<IcEncAcknowledgementService> logger)
{
    /// <summary>Records an exact delivery decision for the current candidate.</summary>
    /// <param name="acknowledgement">Verified acceptance or rejection with its source and candidate identity.</param>
    /// <param name="cancellationToken">Cancels persistence.</param>
    /// <returns>The matched delivery, or null when there is no eligible exact match.</returns>
    /// <exception cref="ArgumentNullException">The acknowledgement is null.</exception>
    /// <exception cref="ArgumentException">The acknowledgement lacks a valid identity or notice reference.</exception>
    public async Task<IcEncAcknowledgementResult?> RecordAsync(IcEncAcknowledgement acknowledgement, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(acknowledgement);
        if (acknowledgement.Specification is not (ProductSpecification.S57 or ProductSpecification.S101 or ProductSpecification.S102) ||
            string.IsNullOrWhiteSpace(acknowledgement.DatasetName) || acknowledgement.DatasetName.Length > 64 ||
            acknowledgement.Edition < 0 || acknowledgement.Update < 0 ||
            !Enum.IsDefined(acknowledgement.Decision) || !Enum.IsDefined(acknowledgement.Source) ||
            acknowledgement.Source == IcEncAcknowledgementSource.Simulation ||
            string.IsNullOrWhiteSpace(acknowledgement.NoticeReference) || acknowledgement.NoticeReference.Length > 256 ||
            acknowledgement.NoticeReference.TrimStart().StartsWith("SIMULATION-", StringComparison.OrdinalIgnoreCase) ||
            acknowledgement.Reason?.Length > 1000 || acknowledgement.VerifiedBy?.Length > 256 ||
            (acknowledgement.Source == IcEncAcknowledgementSource.Email &&
                (string.IsNullOrWhiteSpace(acknowledgement.SourceEventId) || acknowledgement.SourceEventId.Length > 256)) ||
            (acknowledgement.Source == IcEncAcknowledgementSource.Manual && acknowledgement.SourceEventId is not null) ||
            acknowledgement.DeliveryId is null || acknowledgement.DeliveryId == Guid.Empty)
            throw new ArgumentException("The IC-ENC acknowledgement requires an exact product/version and a bounded notice reference.", nameof(acknowledgement));

        var result = await repository.RecordAsync(acknowledgement with { DatasetName = acknowledgement.DatasetName.Trim(), NoticeReference = acknowledgement.NoticeReference.Trim() },
            clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (result is null) return null;

        if (acknowledgement.Source == IcEncAcknowledgementSource.Manual)
            logger.LogWarning("Manual IC-ENC {Decision} recorded for {DatasetName} edition {Edition} update {Update}; delivery {DeliveryId}; already recorded: {AlreadyRecorded}.",
                acknowledgement.Decision, acknowledgement.DatasetName, acknowledgement.Edition, acknowledgement.Update, result.DeliveryId, result.AlreadyRecorded);
        else
            logger.LogInformation("IC-ENC email {Decision} recorded for {DatasetName} edition {Edition} update {Update}; delivery {DeliveryId}; already recorded: {AlreadyRecorded}.",
                acknowledgement.Decision, acknowledgement.DatasetName, acknowledgement.Edition, acknowledgement.Update, result.DeliveryId, result.AlreadyRecorded);
        return result;
    }
}
