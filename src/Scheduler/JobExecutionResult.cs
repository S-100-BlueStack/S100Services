using ProductCatalogue.Contracts;

namespace ProductCatalogue.Scheduler;

/// <summary>Holds the completed execution payload until the worker submits its receipt.</summary>
/// <param name="Request">Typed JSON outcome for source, publication or catalogue work.</param>
/// <param name="Parts">Multipart compiler or validation artifacts.</param>
/// <param name="ValidationPassed">Validation outcome when the job produced validation artifacts.</param>
internal sealed record JobExecutionResult(CompleteJobRequest? Request = null, IReadOnlyList<ProductCatalogueClient.EncPart>? Parts = null, bool? ValidationPassed = null)
{
    /// <summary>Submits the prepared outcome using the protocol appropriate to its payload.</summary>
    /// <param name="client">Authenticated API client.</param>
    /// <param name="job">Exact execution attempt.</param>
    /// <param name="token">Remaining execution and lease lifetime.</param>
    /// <returns>The committed receipt, or null if the attempt is no longer current.</returns>
    internal Task<JobReceipt?> SubmitAsync(ProductCatalogueClient client, ClaimedJob job, CancellationToken token) =>
        Request is not null ? client.CompleteAsync(job, Request, token)
            : client.CompleteEncAsync(job, ValidationPassed, Parts ?? throw new InvalidOperationException("Missing execution artifacts."), token);
}
