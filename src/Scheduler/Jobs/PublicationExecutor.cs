using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Options;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Runs provider transport once for an exact API reservation.</summary>
internal sealed class PublicationExecutor(ProductCatalogueClient client, IcEncFtpsTransport transport,
    IOptionsMonitor<BathymetricSurfaceDeliveryOptions> bathymetry, ILogger<PublicationExecutor> logger)
{
    internal async Task<JobReceipt?> RunAsync(ClaimedJob job, CancellationToken token) {
        var dispatch = await client.PreparePublicationAsync(job, token);
        if (dispatch is null)
            return null;
        if (dispatch.Simulation)
            return await client.SimulatePublicationAsync(job, token);

        if (dispatch.PairTransfers is { Length: > 0 } pair) {
            foreach (var member in pair)
                if (await TransferAsync(job, member, token) is null)
                    return null;
            return await client.FinishPairPublicationAsync(job, token);
        }
        var transfer = dispatch.Transfer ?? throw new InvalidDataException("A live handoff requires an immutable delivery.");
        return await TransferAsync(job, transfer, token);
    }

    private async Task<JobReceipt?> TransferAsync(ClaimedJob job, PublicationInput transfer, CancellationToken token) {
        var delivered = false;
        try {
            var path = Path.Combine(Path.GetTempPath(), $"catalogue-delivery-{transfer.DeliveryId:N}.zip");
            await using var archive = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await client.DownloadPublicationAsync(job, transfer.DeliveryId, archive, token);
            if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 })
                return null;

            if (transfer.Specification == "S102") {
                var settings = bathymetry.CurrentValue;
                if (!settings.CanSend(SendToIcEncMode.Live))
                    throw new InvalidOperationException("The live bathymetric intake is unavailable.");
                await BathymetricFtpsTransport.UploadAsync(settings, transfer.DatasetName, transfer.DeliveryId, archive, token);
            }
            else
                await transport.UploadAsync(transfer, archive, token);
            delivered = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) {
            logger.LogWarning("Publication requires provider reconciliation. JobId: {JobId}. DeliveryId: {DeliveryId}. FailureType: {FailureType}.",
                job.JobId, transfer.DeliveryId, exception.GetType().Name);
        }
        return await client.CompletePublicationAsync(job, new(job.Lease, transfer.DeliveryId, delivered), token);
    }
}
