using ProductCatalogue.Contracts;
using ArcGisHost = ArcGIS.Core.Hosting.Host;
using ProductCatalogue.Scheduler.Jobs;

namespace ProductCatalogue.Scheduler;

/// <summary>Polls the API using one bounded slot per enabled capability and renews its lease independently of ArcGIS work.</summary>
/// <param name="client">Authenticated ProductCatalogue execution client.</param>
/// <param name="services">Resolves only executors needed by the enabled capabilities.</param>
/// <param name="settings">Polling, heartbeat and connectivity policy.</param>
/// <param name="logger">Reports execution IDs and sanitized outcomes.</param>
internal sealed class SchedulerWorker(ProductCatalogueClient client, IServiceProvider services,
    SchedulerSettings settings, ILogger<SchedulerWorker> logger) : BackgroundService
{
    private readonly Guid _instanceId = Guid.NewGuid();

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        var slots = new List<Task>();
        if (settings.BathymetricDetectionEnabled || settings.EncSourceEnabled || settings.CataloguePublicationEnabled)
            slots.Add(InitializeAndPollArcGisAsync(stoppingToken));
        if (settings.PublicationEnabled) {
            slots.Add(PollAsync(ScheduledJobType.PublishProduct, stoppingToken));
            slots.Add(PollAsync(ScheduledJobType.SchedulePublication, stoppingToken));
        }
        if (settings.EncExecutionEnabled) {
            slots.Add(PollAsync(ScheduledJobType.ExportEncMember, stoppingToken));
            slots.Add(PollAsync(ScheduledJobType.ValidateEncMember, stoppingToken));
        }
        if (settings.MailboxExecutionEnabled)
            slots.Add(PollAsync(ScheduledJobType.PollValidationMailbox, stoppingToken));
        if (settings.MaintenanceExecutionEnabled)
            slots.Add(PollAsync(ScheduledJobType.DiscardCandidate, stoppingToken));
        await Task.WhenAll(slots);
    }

    private async Task InitializeAndPollArcGisAsync(CancellationToken stoppingToken) {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        startup.CancelAfter(TimeSpan.FromSeconds(settings.NativeStartupTimeoutSeconds));
        var manager = services.GetRequiredService<IBathyDataManager>();
        var initialization = manager.RunOnStaAsync(() => ArcGisHost.Initialize(ArcGisHost.LicenseProductCode.ArcGISPro), startup.Token);
        await AwaitOrTerminateAsync(initialization, null, startup.Token);
        var slots = new List<Task>();
        if (settings.EncSourceEnabled) {
            var source = services.GetRequiredService<EncSourceExecutor>();
            await AwaitOrTerminateAsync(source.InitializeAsync(), null, startup.Token);
            if (settings.EncDetectionEnabled)
                slots.Add(PollAsync(ScheduledJobType.DetectEncChanges, stoppingToken, settings.EncDetectionIntervalSeconds));
            slots.Add(PollAsync(ScheduledJobType.BuildEncSnapshot, stoppingToken));
        }
        if (settings.CataloguePublicationEnabled) {
            var writer = services.GetRequiredService<EncPublicationWriter>();
            await AwaitOrTerminateAsync(writer.InitializeAsync(), null, startup.Token);
            slots.Add(PollAsync(ScheduledJobType.ReconcileAcceptedPackages, stoppingToken));
        }
        if (settings.BathymetricDetectionEnabled)
            slots.Add(PollAsync(ScheduledJobType.DetectBathymetricChanges, stoppingToken, settings.BathymetricDetectionIntervalSeconds));
        await Task.WhenAll(slots);
    }

    private async Task PollAsync(ScheduledJobType capability, CancellationToken stoppingToken, int? detectionInterval = null) {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested) {
            try {
                var job = await client.ClaimAsync(new ClaimJobRequest(_instanceId, Guid.NewGuid(), capability), stoppingToken, detectionInterval.HasValue);
                if (job is not null)
                    await ExecuteJobAsync(job, capability, stoppingToken);
                if (job is null || detectionInterval.HasValue)
                    await Task.Delay(TimeSpan.FromSeconds(detectionInterval ?? settings.PollSeconds), stoppingToken);

                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                return;
            }
            catch (Exception exception) {
                failures = Math.Min(10, failures + 1);
                var cap = Math.Min(settings.ConnectionBackoffSeconds, settings.PollSeconds * Math.Pow(2, failures - 1));
                var delay = TimeSpan.FromSeconds(cap * (0.5 + 0.5 * Random.Shared.NextDouble()));
                logger.LogWarning("Scheduler request cycle failed. Capability: {Capability}. FailureType: {FailureType}. HttpStatus: {HttpStatus}. RetryDelay: {RetryDelay}.",
                    capability, exception.GetType().Name, (int?)(exception as HttpRequestException)?.StatusCode, delay);
                await Task.Delay(delay, stoppingToken);
            }
        }
    }

    private async Task ExecuteJobAsync(ClaimedJob job, ScheduledJobType capability, CancellationToken stoppingToken) {
        if (job.LeaseLifetime <= TimeSpan.Zero)
            return;
        if (job.JobType != capability || job.Lease.InstanceId != _instanceId)
            throw new InvalidDataException("ProductCatalogue returned a claim that does not match the execution slot.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.ExecutionTimeoutSeconds));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        lifetime.CancelAfter(job.LeaseLifetime);
        try {
            var verified = await client.CheckAsync(job, renew: false, lifetime.Token);
            if (verified is null || verified.LeaseLifetime <= TimeSpan.Zero)
                return;
            lifetime.CancelAfter(verified.LeaseLifetime);

            using var stopHeartbeat = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var heartbeat = MaintainLeaseAsync(job, verified.LeaseLifetime, lifetime, stopHeartbeat.Token);
            try {
                var receipt = await ExecuteWithDeadlineAsync(job, lifetime.Token);

                if (receipt is null)
                    logger.LogWarning("The API rejected a stale execution receipt. JobId: {JobId}.", job.JobId);
                else
                    logger.LogInformation("The API accepted the execution receipt. JobId: {JobId}. State: {State}.", job.JobId, receipt.State);
            }
            finally {
                await stopHeartbeat.CancelAsync();
                await heartbeat;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) {
            logger.LogInformation("Scheduler execution stopped after shutdown or lease loss. JobId: {JobId}.", job.JobId);
        }
    }

    private async Task<JobReceipt?> ExecuteWithDeadlineAsync(ClaimedJob job, CancellationToken token) {
        var execution = Task.Run(() => ExecuteAndReportAsync(job, token), token);
        await AwaitOrTerminateAsync(execution, job.JobId, token);
        return await execution;
    }

    private async Task AwaitOrTerminateAsync(Task execution, Guid? jobId, CancellationToken token) {
        try {
            await execution.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) {
            if (await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(settings.StopGraceSeconds))) != execution) {
                // A native call cannot be aborted on its STA thread. Exit rather than hold a slot or renew forever.
                logger.LogCritical("A cancelled operation did not stop within the configured grace period. JobId: {JobId}.", jobId);
                Environment.Exit(1);
            }
            await execution;
            token.ThrowIfCancellationRequested();
        }
    }

    private async Task<JobReceipt?> ExecuteAndReportAsync(ClaimedJob job, CancellationToken token) {
        try {
            if (job.JobType == ScheduledJobType.ReconcileAcceptedPackages)
                return await services.GetRequiredService<EncPublicationWriter>().RunAsync(job, token);
            if (job.JobType == ScheduledJobType.SchedulePublication)
                return await client.ExecuteCatalogueMaintenanceAsync(job, token);
            if (job.JobType == ScheduledJobType.PollValidationMailbox)
                return await services.GetRequiredService<ValidationMailboxExecutor>().RunAsync(job, token);
            if (job.JobType is ScheduledJobType.DetectEncChanges or ScheduledJobType.BuildEncSnapshot)
                return await services.GetRequiredService<EncSourceExecutor>().RunAsync(job, token);
            if (job.JobType == ScheduledJobType.PublishProduct)
                return await services.GetRequiredService<PublicationExecutor>().RunAsync(job, token);
            if (job.JobType == ScheduledJobType.DiscardCandidate)
                return await client.DiscardAsync(job, token);
            if (job.JobType != ScheduledJobType.DetectBathymetricChanges)
                return await services.GetRequiredService<EncMemberExecutor>().RunAsync(job, token);

            var detector = services.GetRequiredService<DetectBathymetricSurfaceChangesJob>();
            var plan = job.BathymetricScan ?? throw new InvalidDataException("A leased bathymetric scan requires an exact source window.");
            var result = await detector.RunAsync(plan, token);
            return await client.CompleteAsync(job, plan, result, token);
        }
        catch (S100FC.ProductCatalogue.Archive.EncSourceArchiveDisabledException exception) when (!token.IsCancellationRequested) {
            logger.LogWarning("ENC source archive unavailable. JobId: {JobId}. {Diagnostic}", job.JobId, exception.Message);
            return await client.FailAsync(job, JobFailureCode.ExecutionFailed, token);
        }
        catch (Exception exception) when (!token.IsCancellationRequested) {
            logger.LogWarning("Scheduler execution failed. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}. FailureType: {FailureType}. HttpStatus: {HttpStatus}.",
                job.JobId, job.JobType, job.Attempt, exception.GetType().Name, (int?)(exception as HttpRequestException)?.StatusCode);
            return await client.FailAsync(job,
                exception is NotImplementedException ? JobFailureCode.ExecutionNotImplemented : JobFailureCode.ExecutionFailed, token);
        }
    }

    private async Task MaintainLeaseAsync(ClaimedJob job, TimeSpan remaining, CancellationTokenSource lifetime, CancellationToken stopToken) {
        var heartbeat = TimeSpan.FromSeconds(settings.HeartbeatSeconds);
        var delay = Min(heartbeat, remaining / 3);
        while (!stopToken.IsCancellationRequested) {
            try {
                await Task.Delay(delay, stopToken);
                var renewal = await client.CheckAsync(job, renew: true, stopToken);
                if (renewal is null || renewal.LeaseLifetime <= TimeSpan.Zero) {
                    await lifetime.CancelAsync();
                    return;
                }
                lifetime.CancelAfter(renewal.LeaseLifetime);
                delay = Min(heartbeat, renewal.LeaseLifetime / 3);
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested) {
                return;
            }
            catch (Exception exception) {
                // A connectivity error is not proof of a lease loss. The independently enforced deadline still applies.
                logger.LogWarning("Scheduler heartbeat could not be confirmed. JobId: {JobId}. FailureType: {FailureType}.",
                    job.JobId, exception.GetType().Name);
                delay = Min(heartbeat, TimeSpan.FromSeconds(2));
            }
        }
    }

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;
}
