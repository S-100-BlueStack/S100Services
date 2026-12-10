namespace ProductCatalogueAPI.Catalogue;

/// <summary>Refreshes the shared catalogue independently of HTTP traffic and retains the last complete observation on failure.</summary>
internal sealed class S128CatalogueRefreshService(S128SurfaceCatalogue catalogue) : BackgroundService
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);
    /// <summary>Retry a failed scan promptly rather than waiting another full refresh interval.</summary>
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            var delay = RefreshInterval;
            while (!stoppingToken.IsCancellationRequested) {
                await Task.Delay(delay, stoppingToken);
                try {
                    await catalogue.RefreshAsync(stoppingToken);
                    delay = RefreshInterval;
                }
                catch (CatalogueUnavailableException) {
                    // Keep the last complete snapshot and retry promptly within its age budget.
                    delay = RetryInterval;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
