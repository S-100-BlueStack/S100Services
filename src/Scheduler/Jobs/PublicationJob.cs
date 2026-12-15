using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution.Publication;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Options;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Performs each non-repeatable distributor handoff reserved under the current lease.</summary>
internal sealed class PublicationJob(ProductCatalogueClient client, IcEncFtpsTransport transport, IOptionsMonitor<SendToIcEncOptions> options, IHostEnvironment environment, ILogger<PublicationJob> logger)
{
    /// <summary>Reports an exact outcome for each reserved delivery. An ambiguous transfer remains protected.</summary>
    internal async Task<JobExecutionResult?> RunAsync(ClaimedJob job, JobLeaseStatus plan, CancellationToken token) {
        if (plan.Publication is not { Length: > 0 } transfers)
            throw new InvalidDataException("A publication job requires reserved delivery IDs.");

        foreach (var transfer in transfers) {
            EnsureMode(transfer.Mode, ConfiguredMode(transfer.Specification), environment.IsDevelopment());
        }

        var outcomes = new List<PublicationOutcome>(transfers.Length);
        foreach (var transfer in transfers) {
            var delivered = false;
            try {
                var path = Path.Combine(Path.GetTempPath(), $"catalogue-delivery-{transfer.DeliveryId:N}.zip");
                await using var archive = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                logger.LogInformation("Downloading publication input. JobId: {JobId}. DeliveryId: {DeliveryId}.", job.JobId, transfer.DeliveryId);
                await client.DownloadPublicationAsync(job, transfer.DeliveryId, archive, token);
                if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 })
                    return null;
                EnsureMode(transfer.Mode, ConfiguredMode(transfer.Specification), environment.IsDevelopment());
                if (transfer.Mode == SendToIcEncMode.Simulation) {
                    token.ThrowIfCancellationRequested();
                    delivered = true;
                    logger.LogInformation("Distributor upload simulated; no provider contacted. JobId: {JobId}. DeliveryId: {DeliveryId}.", job.JobId, transfer.DeliveryId);
                }
                else {
                    logger.LogInformation("Distributor upload started. JobId: {JobId}. DeliveryId: {DeliveryId}.", job.JobId, transfer.DeliveryId);
                    await transport.UploadAsync(transfer, archive, token);
                    delivered = true;
                    logger.LogInformation("Distributor upload completed. JobId: {JobId}. DeliveryId: {DeliveryId}.", job.JobId, transfer.DeliveryId);
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested) {
                logger.LogWarning("Publication did not complete. JobId: {JobId}. DeliveryId: {DeliveryId}. Mode: {Mode}. FailureType: {FailureType}.",
                    job.JobId, transfer.DeliveryId, transfer.Mode, exception.GetType().Name);
            }
            outcomes.Add(new(transfer.DeliveryId, delivered));
        }

        return new(Request: new(job.Lease, Transfers: outcomes.ToArray()));
    }

    /// <summary>Uses the independent transport profile selected by the API-owned specification.</summary>
    private SendToIcEncMode ConfiguredMode(string specification) =>
        (specification == "S102" ? options.Get(SendToIcEncOptions.BathymetricSectionName) : options.CurrentValue).Mode;

    /// <summary>Rejects mismatched or disabled modes before any external transport can run.</summary>
    internal static void EnsureMode(SendToIcEncMode assigned, SendToIcEncMode configured, bool development) {
        if (assigned != configured || assigned is not (SendToIcEncMode.Live or SendToIcEncMode.Simulation) ||
            (assigned == SendToIcEncMode.Simulation && !development))
            throw new InvalidOperationException("Publication mode is unsupported or differs between API and Scheduler.");
    }
}
