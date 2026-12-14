namespace ProductCatalogueAPI.Data.Models;

/// <summary>Outcome of dismissing an exact failed ENC package, independently of provider acceptance.</summary>
public enum EncPackageFailureAcknowledgementStatus
{
    /// <summary>The exact rejected candidates were retired atomically; any protected peer remains associated with the package.</summary>
    Acknowledged,
    /// <summary>The same package was already acknowledged; no newer state was changed.</summary>
    AlreadyAcknowledged,
    /// <summary>The snapshot is missing, replaced, healthy, held or still actively building.</summary>
    Conflict
}

/// <summary>Durable acknowledgement receipt; the cutoff is not changed by retries.</summary>
/// <param name="Status">Whether this invocation committed, replayed or conflicted.</param>
/// <param name="AcknowledgedAtUtc">Audit time of the original acknowledgement, not the source replay boundary.</param>
public sealed record EncPackageFailureAcknowledgementResult(EncPackageFailureAcknowledgementStatus Status, DateTime? AcknowledgedAtUtc = null);
