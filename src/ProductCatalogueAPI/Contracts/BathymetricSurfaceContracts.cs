using System.ComponentModel.DataAnnotations;

namespace ProductCatalogueAPI.Contracts;

/// <summary>Supplies the output of one reserved bathymetric export as multipart form data.</summary>
public sealed class BathymetricExportCompletion
{
    /// <summary>Indicates whether the producer's validator passed the export.</summary>
    [Required]
    public bool? ValidationPassed { get; init; }

    /// <summary>Gets the exchange-set ZIP. Required when validation passes.</summary>
    public IFormFile? ExchangeSet { get; init; }

    /// <summary>Gets an optional VLD diagnostic from the producer's validator.</summary>
    public IFormFile? ValidationArtifact { get; init; }
}

/// <summary>Identifies the accepted durable publication request.</summary>
/// <param name="JobId">Identifier assigned by the API.</param>
/// <param name="ExportId">Immutable export selected for this submission.</param>
public sealed record BathymetricSendResponse(string JobId, Guid ExportId);


/// <summary>Records an operator's confirmed receipt or confirmed absence at the bathymetric intake.</summary>
/// <param name="ReceivedByIcEnc">Whether the receiver confirmed possession of the exact delivery.</param>
public sealed record ReconcileBathymetricDeliveryRequest([Required] bool? ReceivedByIcEnc);

/// <summary>Operator evidence resolving a handoff whose original worker stopped before recording a result.</summary>
/// <param name="JobId">Exact terminal publication job that reserved the handoff.</param>
/// <param name="ReceivedByIcEnc">Whether the provider confirmed possession of this exact delivery.</param>
/// <param name="WorkerStopped">Operator confirmation that the original worker can no longer reach the provider.</param>
/// <param name="EvidenceReference">Opaque incident or provider reference for the independently verified outcome.</param>
public sealed record ReconcileOrphanedBathymetricDeliveryRequest(
    [Required, StringLength(100)] string JobId, [Required] bool? ReceivedByIcEnc, [Required] bool? WorkerStopped,
    [Required, StringLength(128)] string EvidenceReference);

/// <summary>Explicit test outcome for a simulated bathymetric handoff. The route supplies its exact identity.</summary>
/// <param name="Accepted">True to accept the test candidate, or false to reject it.</param>
public sealed record SimulateBathymetricDecisionRequest(bool? Accepted);
