namespace ProductCatalogueAPI.Catalogue;

/// <summary>Refreshes the shared catalogue independently of HTTP traffic and retains the last complete observation on failure.</summary>
internal sealed class S128CatalogueRefreshService(S128SurfaceCatalogue catalogue) : BackgroundService
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            while (!stoppingToken.IsCancellationRequested) {
                await Task.Delay(RefreshInterval, stoppingToken);
                try {
                    await catalogue.RefreshAsync(stoppingToken);
                }
                catch (CatalogueUnavailableException) {
                    // The reader has logged the failure. A subsequent tick retries; requests never queue scans.
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
