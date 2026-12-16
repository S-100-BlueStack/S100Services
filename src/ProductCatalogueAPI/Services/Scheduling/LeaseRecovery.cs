namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Expired work is resolved even when no Scheduler instance is polling.</summary>
internal sealed class LeaseRecovery(IServiceScopeFactory scopes, ILogger<LeaseRecovery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token) {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do {
            try {
                await using var scope = scopes.CreateAsyncScope();
                var completion = scope.ServiceProvider.GetRequiredService<JobCompletionService>();
                while (!token.IsCancellationRequested && await completion.RecoverExpiredAsync(token)) { }
            }
            catch (Exception e) when (!token.IsCancellationRequested) {
                logger.LogWarning("Lease recovery deferred. FailureType {FailureType}.", e.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(token));
    }
}
