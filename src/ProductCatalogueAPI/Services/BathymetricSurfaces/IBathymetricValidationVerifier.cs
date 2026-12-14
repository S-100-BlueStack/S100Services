using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Services.BathymetricSurfaces;

/// <summary>Interprets the actual S-102 validator evidence and derives registration metadata from verified production inputs.</summary>
/// <remarks>The deployment must supply a trusted implementation for its real validator. No report format or successful production implementation is assumed by the API.</remarks>
public interface IBathymetricValidationVerifier
{
    /// <summary>Checks technical validation, exact artifact identity, S-102 edition/update and required catalogue metadata.</summary>
    /// <param name="plan">Immutable production reservation.</param>
    /// <param name="exchangeSet">Exact exchange-set bytes that would be persisted and distributed.</param>
    /// <param name="validationReport">Exact provider report bytes, not a producer-supplied success flag.</param>
    /// <param name="token">Cancels local verification.</param>
    /// <returns>Verified registration metadata, or null if validation or metadata cannot be established.</returns>
    /// <remarks>Must be deterministic and bounded; this runs under the receipt transaction. Do not contact a remote service or mutate external state here. The implementation must prove that the report describes these exact bytes, not just trust a filename or hash asserted by the producer.</remarks>
    Task<BathymetricRegistrationMetadata?> VerifyAsync(BathymetricExportPlan plan, ReadOnlyMemory<byte> exchangeSet, ReadOnlyMemory<byte> validationReport, CancellationToken token);
}

/// <summary>Signals that successful production cannot be admitted without an installed trusted validator adapter.</summary>
public sealed class BathymetricValidationUnavailableException() : InvalidOperationException("No trusted S-102 technical validation verifier is configured.");
