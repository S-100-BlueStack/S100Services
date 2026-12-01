using ArcGIS.Core.Data;
using ProductCatalogue.Contracts;
using S100FC.ProductCatalogue;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Writes accepted ENC pairs to S-128 using the Scheduler's dedicated writer account.</summary>
internal sealed class EncPublicationWriter(ProductCatalogueClient client, IConfiguration configuration, ILogger<EncPublicationWriter> logger) : IDisposable
{
    private IProductManager? _manager;

    /// <summary>Connects the writer only on Scheduler instances that explicitly enable finalization.</summary>
    internal async Task InitializeAsync() {
        var path = configuration["Connections:S128PublicationConnection"];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Configure the Scheduler's dedicated S-128 publication connection.");
        var uri = new Uri(path);
        _manager = await ProductManagerGDB.CreateInstanceAsync(() =>
            string.Equals(Path.GetExtension(path), ".gdb", StringComparison.OrdinalIgnoreCase)
                ? new Geodatabase(new FileGeodatabaseConnectionPath(uri))
                : new Geodatabase(new DatabaseConnectionFile(uri)), "Scheduler publication");
    }

    /// <summary>Publishes each exact accepted pair and confirms its SQL result through the current lease.</summary>
    internal async Task<JobReceipt?> RunAsync(ClaimedJob job, CancellationToken token) {
        var writer = _manager?.ElectronicProductManager ?? throw new InvalidOperationException("The S-128 publication writer is unavailable.");
        var pending = await client.PendingCataloguePublicationsAsync(job, token);
        if (pending is null)
            return null;
        var incomplete = false;
        foreach (var id in pending) {
            token.ThrowIfCancellationRequested();
            try {
                var plan = await client.PrepareCataloguePublicationAsync(job, id, token);
                if (plan is null) {
                    incomplete = true;
                    continue;
                }
                if (plan.PackageId != id)
                    throw new InvalidDataException("The API returned a different accepted package.");
                if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 })
                    return null;
                await writer.PublishAcceptedEncPackageAsync(new(plan.PackageId, plan.S57DatasetName, plan.S57Edition, plan.S57Update,
                    plan.S101DatasetName, plan.S101Edition, plan.S101Update, plan.DetectedAtUtc, plan.DatasetYaml, plan.CompilerIndex, plan.CatalogueSignature,
                    (plan.S57BaseEdition, plan.S57BaseUpdate, plan.S101BaseEdition, plan.S101BaseUpdate)) {
                    S57DetectedAtUtc = plan.S57DetectedAtUtc
                }, token);
                if (await client.CompleteCataloguePublicationAsync(job, id, token) is null)
                    incomplete = true;
            }
            catch (Exception exception) when (!token.IsCancellationRequested) {
                incomplete = true;
                logger.LogWarning("Accepted package still requires S-128 reconciliation. PackageId: {PackageId}. FailureType: {FailureType}.",
                    id, exception.GetType().Name);
            }
        }
        // SQL acceptance remains durable after failure; the next lease retries any unconfirmed pair.
        return incomplete
            ? await client.FailAsync(job, JobFailureCode.ExecutionFailed, token)
            : await client.ExecuteCatalogueMaintenanceAsync(job, token);
    }

    /// <inheritdoc/>
    public void Dispose() => (_manager as IDisposable)?.Dispose();
}
