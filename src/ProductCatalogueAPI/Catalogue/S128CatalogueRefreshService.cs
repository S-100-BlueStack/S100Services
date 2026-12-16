using ProductCatalogueAPI.Services.PackageManagement;

namespace ProductCatalogueAPI.Catalogue;

/// <summary>Refreshes the shared catalogue independently of HTTP traffic and retains the last complete observation on failure.</summary>
internal sealed class S128CatalogueRefreshService(S128SurfaceCatalogue catalogue, MembershipService membership, ILogger<S128CatalogueRefreshService> logger) : BackgroundService
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);
    /// <summary>Retry a failed scan promptly rather than waiting another full refresh interval.</summary>
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    public override async Task StartAsync(CancellationToken token) {
        await SyncAsync(token);
        await base.StartAsync(token);
    }

    private async Task SyncAsync(CancellationToken token) {
        var conflicts = await membership.SyncAsync(catalogue.Members, token);
        if (conflicts > 0) logger.LogWarning("Deferred {ConflictCount} conflicting package mappings or versions.", conflicts);
    }
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            var delay = RefreshInterval;
            while (!stoppingToken.IsCancellationRequested) {
                await Task.Delay(delay, stoppingToken);
                try {
                    await catalogue.RefreshAsync(stoppingToken);
                    await SyncAsync(stoppingToken);
                    delay = RefreshInterval;
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested) {
                    logger.LogWarning("Catalogue refresh deferred. FailureType {FailureType}.", error.GetType().Name);
                    // Keep the last complete snapshot and retry promptly within its age budget.
                    delay = RetryInterval;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
