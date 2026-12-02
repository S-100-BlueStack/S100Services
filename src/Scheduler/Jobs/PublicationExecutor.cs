using ProductCatalogue.Contracts;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Performs each non-repeatable distributor handoff reserved under the current lease.</summary>
internal sealed class PublicationExecutor(ProductCatalogueClient client, IcEncFtpsTransport transport, ILogger<PublicationExecutor> logger)
{
    /// <summary>Reports an exact outcome for each reserved delivery. An ambiguous transfer remains protected.</summary>
    internal async Task<JobReceipt?> RunAsync(ClaimedJob job, JobLeaseStatus plan, CancellationToken token) {
        if (plan.Publication is not { Length: > 0 } transfers)
            throw new InvalidDataException("A publication job requires reserved delivery IDs.");

        var outcomes = new List<PublicationOutcome>(transfers.Length);
        foreach (var transfer in transfers) {
            var delivered = false;
            try {
                var path = Path.Combine(Path.GetTempPath(), $"catalogue-delivery-{transfer.DeliveryId:N}.zip");
                await using var archive = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                await client.DownloadPublicationAsync(job, transfer.DeliveryId, archive, token);
                if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 })
                    return null;
                await transport.UploadAsync(transfer, archive, token);
                delivered = true;
            }
            catch (Exception exception) when (!token.IsCancellationRequested) {
                logger.LogWarning("Publication requires provider confirmation. JobId: {JobId}. DeliveryId: {DeliveryId}. FailureType: {FailureType}.",
                    job.JobId, transfer.DeliveryId, exception.GetType().Name);
            }
            outcomes.Add(new(transfer.DeliveryId, delivered));
        }

        return await client.CompleteAsync(job, new(job.Lease, Transfers: outcomes.ToArray()), token);
    }
}
