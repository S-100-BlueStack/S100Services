using System.Diagnostics;
using System.Net.Sockets;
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
        logger.LogInformation("Scheduler started. InstanceId: {InstanceId}. ApiBaseUrl: {ApiBaseUrl}. PollSeconds: {PollSeconds}. HeartbeatSeconds: {HeartbeatSeconds}. RequestTimeoutSeconds: {RequestTimeoutSeconds}. ExecutionTimeoutSeconds: {ExecutionTimeoutSeconds}.",
            _instanceId, settings.GetApiBaseUri(), settings.PollSeconds, settings.HeartbeatSeconds, settings.RequestTimeoutSeconds, settings.ExecutionTimeoutSeconds);
        using var slotsLifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var slots = new List<Task>();
        if (settings.EncSourceEnabled || settings.CataloguePublicationEnabled)
            slots.Add(InitializeAndPollArcGisAsync(slotsLifetime.Token));
        if (settings.PublicationEnabled)
            slots.Add(PollAsync(ScheduledJobType.PublishDataset, slotsLifetime.Token));
        if (settings.EncExecutionEnabled)
            slots.Add(PollAsync(ScheduledJobType.ValidateDataset, slotsLifetime.Token));
        try {
            if (slots.Count == 0)
                return;
            // A startup failure must not be hidden by another slot that polls indefinitely.
            var first = await Task.WhenAny(slots);
            await first;
            if (!stoppingToken.IsCancellationRequested)
                throw new InvalidOperationException("A Scheduler execution slot stopped unexpectedly.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception exception) {
            logger.LogCritical("Scheduler execution slot stopped unexpectedly. Diagnostic: {Diagnostic}. StackTrace: {StackTrace}.", DescribeFailure(exception), exception.StackTrace);
            throw;
        }
        finally {
            await slotsLifetime.CancelAsync();
            try { await Task.WhenAll(slots); }
            catch (OperationCanceledException) when (slotsLifetime.IsCancellationRequested) { }
            finally { logger.LogInformation("Scheduler stopped. InstanceId: {InstanceId}.", _instanceId); }
        }
    }

    private async Task InitializeAndPollArcGisAsync(CancellationToken stoppingToken) {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        startup.CancelAfter(TimeSpan.FromSeconds(settings.NativeStartupTimeoutSeconds));
        var manager = services.GetRequiredService<IBathyDataManager>();
        logger.LogInformation("Initializing ArcGIS CoreHost.");
        var initialization = manager.RunOnStaAsync(() => ArcGisHost.Initialize(ArcGisHost.LicenseProductCode.ArcGISPro), startup.Token);
        await AwaitOrTerminateAsync(initialization, null, startup.Token);
        logger.LogInformation("ArcGIS CoreHost initialized.");
        var slots = new List<Task>();
        if (settings.EncSourceEnabled) {
            var source = services.GetRequiredService<EncSourceExecutor>();
            logger.LogInformation("Initializing ENC source reader.");
            await AwaitOrTerminateAsync(source.InitializeAsync(), null, startup.Token);
            logger.LogInformation("ENC source reader initialized.");
        }
        if (settings.CataloguePublicationEnabled) {
            var writer = services.GetRequiredService<EncPublicationWriter>();
            logger.LogInformation("Initializing S-128 publication writer.");
            await AwaitOrTerminateAsync(writer.InitializeAsync(), null, startup.Token);
            logger.LogInformation("S-128 publication writer initialized.");
        }
        if (settings.EncSourceEnabled && settings.EncDetectionEnabled)
            slots.Add(PollAsync(ScheduledJobType.DetectENCChanges, stoppingToken, settings.EncDetectionIntervalSeconds));
        if (settings.EncSourceEnabled && settings.EncExecutionEnabled)
            slots.Add(PollAsync(ScheduledJobType.ExportDataset, stoppingToken));
        if (settings.CataloguePublicationEnabled)
            slots.Add(PollAsync(ScheduledJobType.ApplyAcceptedDataset, stoppingToken));
        if (slots.Count == 0) {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            return;
        }
        await Task.WhenAll(slots);
    }

    private async Task PollAsync(ScheduledJobType capability, CancellationToken stoppingToken, int? detectionInterval = null) {
        var failures = 0;
        logger.LogInformation("Scheduler polling slot started. Capability: {Capability}. IntervalSeconds: {IntervalSeconds}.", capability, detectionInterval ?? settings.PollSeconds);
        while (!stoppingToken.IsCancellationRequested) {
            try {
                if (detectionInterval.HasValue)
                    await client.EnqueueDetectionAsync(stoppingToken);
                var job = await client.ClaimAsync(new ClaimJobRequest(_instanceId, Guid.NewGuid(), capability), stoppingToken);
                if (failures > 0)
                    logger.LogInformation("Scheduler API communication restored. Capability: {Capability}. PreviousFailures: {PreviousFailures}.", capability, failures);
                failures = 0;
                if (job is not null)
                    await ExecuteJobAsync(job, capability, stoppingToken);
                else
                    logger.LogDebug("No queued job available. Capability: {Capability}.", capability);
                if (job is null || detectionInterval.HasValue)
                    await Task.Delay(TimeSpan.FromSeconds(detectionInterval ?? settings.PollSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                return;
            }
            catch (Exception exception) {
                failures = Math.Min(10, failures + 1);
                var cap = Math.Min(settings.ConnectionBackoffSeconds, settings.PollSeconds * Math.Pow(2, failures - 1));
                var delay = TimeSpan.FromSeconds(cap * (0.5 + 0.5 * Random.Shared.NextDouble()));
                if (IsApiConnectionRefused(exception)) {
                    logger.LogWarning("Cannot connect to ProductCatalogue API at {ApiBaseUrl}. Connection refused. Verify that the API is running and listening on this address. Capability: {Capability}. Retrying in {RetrySeconds:F1} seconds.",
                        settings.GetApiBaseUri(), capability, delay.TotalSeconds);
                }
                else {
                    logger.LogWarning("Scheduler request cycle failed. Capability: {Capability}. RetryDelay: {RetryDelay}. Diagnostic: {Diagnostic}.",
                        capability, delay, DescribeFailure(exception));
                }
                try { await Task.Delay(delay, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            }
        }
    }

    private async Task ExecuteJobAsync(ClaimedJob job, ScheduledJobType capability, CancellationToken stoppingToken) {
        var started = Stopwatch.GetTimestamp();
        if (job.JobType != capability || job.Lease.InstanceId != _instanceId)
            throw new InvalidDataException("ProductCatalogue returned a claim that does not match the execution slot.");

        logger.LogInformation("Job claimed. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}. DatasetName: {DatasetName}. Specification: {Specification}. LeaseLifetime: {LeaseLifetime}.",
            job.JobId, job.JobType, job.Attempt, job.EncMember?.DatasetName, job.EncMember?.Specification, job.LeaseLifetime);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.ExecutionTimeoutSeconds));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        lifetime.CancelAfter(job.LeaseLifetime > TimeSpan.Zero ? job.LeaseLifetime : TimeSpan.Zero);
        using var stopHeartbeat = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        Task heartbeat = Task.CompletedTask;
        JobExecutionResult? result = null;
        var failure = JobFailureCode.ExecutionFailed;
        var stage = "Verify";
        var terminate = false;
        var receiptInProgress = 0;
        var completed = false;
        try {
            logger.LogInformation("Verifying job. JobId: {JobId}.", job.JobId);
            var verified = await client.CheckAsync(job, renew: false, lifetime.Token, prepare: true);
            if (verified is null || verified.LeaseLifetime <= TimeSpan.Zero) {
                logger.LogWarning("Job verification rejected or lease expired. JobId: {JobId}.", job.JobId);
                return;
            }
            lifetime.CancelAfter(verified.LeaseLifetime);
            heartbeat = MaintainLeaseAsync(job, verified.LeaseLifetime, lifetime, stopHeartbeat.Token, () => Volatile.Read(ref receiptInProgress) != 0);
            logger.LogInformation("Job verified. JobId: {JobId}. DatasetName: {DatasetName}. Edition: {Edition}. Update: {Update}. LeaseLifetime: {LeaseLifetime}.",
                job.JobId, job.EncMember?.DatasetName ?? verified.Snapshot?.DatasetName, job.EncMember?.Edition ?? verified.Snapshot?.Edition, job.EncMember?.Update, verified.LeaseLifetime);

            stage = "Execute";
            logger.LogInformation("Job execution started. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}.", job.JobId, job.JobType, job.Attempt);
            var execution = Task.Run(() => ExecuteAsync(job, verified, lifetime.Token), lifetime.Token);
            try {
                result = await execution.WaitAsync(lifetime.Token);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) {
                if (await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(settings.StopGraceSeconds))) != execution) {
                    // A native call may still be writing. Do not release its lease for another worker until this process has stopped.
                    terminate = true;
                    logger.LogCritical("Job did not stop after cancellation. JobId: {JobId}. Process will exit; API lease recovery is required.", job.JobId);
                }
                else {
                    await execution;
                }
                throw;
            }
            if (result is not null)
                logger.LogInformation("Job execution completed. JobId: {JobId}. Elapsed: {Elapsed}.", job.JobId, Stopwatch.GetElapsedTime(started));
            else
                logger.LogWarning("Job execution returned no result. JobId: {JobId}.", job.JobId);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) {
            logger.LogWarning("Job cancelled. JobId: {JobId}. Stage: {Stage}. Reason: {Reason}. Elapsed: {Elapsed}.", job.JobId, stage,
                stoppingToken.IsCancellationRequested ? "Shutdown" : deadline.IsCancellationRequested ? "Execution timeout" : "Lease lost or expired", Stopwatch.GetElapsedTime(started));
        }
        catch (Exception exception) {
            failure = exception is NotImplementedException ? JobFailureCode.ExecutionNotImplemented : JobFailureCode.ExecutionFailed;
            logger.LogError("Job execution failed. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}. Stage: {Stage}. Diagnostic: {Diagnostic}. StackTrace: {StackTrace}.",
                job.JobId, job.JobType, job.Attempt, stage, DescribeFailure(exception), exception.StackTrace);
        }
        finally {
            try {
                if (!terminate) {
                    // A completion receipt can invalidate its lease before the response reaches this worker.
                    Volatile.Write(ref receiptInProgress, 1);
                    completed = await SubmitReceiptAsync(job, result, failure, lifetime.Token);
                }
            }
            finally {
                await stopHeartbeat.CancelAsync();
                await heartbeat;
                if (job.EncMember is not null)
                    EncMemberExecutor.FinalizeWorkspace(EncMemberExecutor.GetWorkspacePath(job.Lease.LeaseId), completed && result?.ValidationPassed != false, logger, job.JobId);
                logger.LogInformation("Job attempt ended. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}. Elapsed: {Elapsed}.",
                    job.JobId, job.JobType, job.Attempt, Stopwatch.GetElapsedTime(started));
                if (terminate)
                    Environment.Exit(1);
            }
        }
    }

    /// <summary>Finalizes the exact attempt even when execution failed or its cancellation token has expired.</summary>
    /// <param name="job">The API-issued execution identity.</param>
    /// <param name="result">Completed work, or null when no success receipt can be submitted.</param>
    /// <param name="failure">Failure classification used if completion cannot be confirmed.</param>
    /// <param name="token">The remaining execution and lease lifetime for result transfer.</param>
    /// <returns>True only when the API confirms a successful result receipt.</returns>
    private async Task<bool> SubmitReceiptAsync(ClaimedJob job, JobExecutionResult? result, JobFailureCode failure, CancellationToken token) {
        if (result is not null && !token.IsCancellationRequested) {
            try {
                logger.LogInformation("Submitting job result receipt. JobId: {JobId}.", job.JobId);
                var receipt = await result.SubmitAsync(client, job, token);
                if (receipt is not null) {
                    logger.LogInformation("Job result receipt accepted. JobId: {JobId}. State: {State}.", job.JobId, receipt.State);
                    return receipt.State == ScheduledJobState.Succeeded;
                }
                logger.LogWarning("Job result receipt rejected by API. JobId: {JobId}. Attempt may no longer be current.", job.JobId);
            }
            catch (ProductCatalogueClient.EncReceiptRejectedException exception) {
                // Only a confirmed content rejection is terminal. Transport and read failures still use the configured retry policy.
                var permanent = EncReceiptRejection.IsPermanent(exception.Reason);
                if (permanent)
                    failure = JobFailureCode.ResultRejected;
                logger.LogError("API rejected ENC result. JobId: {JobId}. DatasetName: {DatasetName}. Specification: {Specification}. Edition: {Edition}. Update: {Update}. Reason: {Reason}. Inspect the API verification log. RetryPolicy: {RetryPolicy}.",
                    job.JobId, job.EncMember?.DatasetName, job.EncMember?.Specification, job.EncMember?.Edition, job.EncMember?.Update, exception.Reason,
                    permanent ? "No automatic retry" : "Configured retry policy");
            }
            catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.BadRequest) {
                logger.LogError("API returned HTTP 400 for job result without a recognized rejection code. JobId: {JobId}. Inspect API request logs. Existing retry policy applies.", job.JobId);
            }
            catch (Exception exception) {
                logger.LogError("Job result receipt could not be confirmed. JobId: {JobId}. Diagnostic: {Diagnostic}.", job.JobId, DescribeFailure(exception));
            }
        }

        // The execution token can already be cancelled. Bound the fallback independently; the API rejects stale leases and cannot overwrite a committed receipt.
        using var receiptTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(settings.RequestTimeoutSeconds * 3 + 2));
        try {
            logger.LogInformation("Submitting job failure receipt. JobId: {JobId}. Failure: {Failure}.", job.JobId, failure);
            var receipt = await client.FailAsync(job, failure, receiptTimeout.Token);
            if (receipt is not null)
                logger.LogWarning("Job failure receipt accepted. JobId: {JobId}. State: {State}.", job.JobId, receipt.State);
            else
                logger.LogWarning("Job failure receipt rejected. JobId: {JobId}. Attempt expired, cancelled or already finalized; API lease recovery applies if still running.", job.JobId);
        }
        catch (Exception exception) {
            logger.LogError("Job failure receipt could not be confirmed. JobId: {JobId}. API lease recovery required. Diagnostic: {Diagnostic}.", job.JobId, DescribeFailure(exception));
        }
        return false;
    }

    private async Task AwaitOrTerminateAsync(Task execution, Guid? jobId, CancellationToken token) {
        try {
            await execution.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) {
            if (await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(settings.StopGraceSeconds))) != execution) {
                logger.LogCritical("A cancelled operation did not stop within the configured grace period. JobId: {JobId}.", jobId);
                Environment.Exit(1);
            }
            await execution;
            token.ThrowIfCancellationRequested();
        }
    }

    private async Task<JobExecutionResult?> ExecuteAsync(ClaimedJob job, JobLeaseStatus plan, CancellationToken token) => job.JobType switch {
        ScheduledJobType.ApplyAcceptedDataset => await services.GetRequiredService<EncPublicationWriter>().RunAsync(job, token),
        ScheduledJobType.DetectENCChanges => await services.GetRequiredService<EncSourceExecutor>().RunAsync(job, plan, token),
        ScheduledJobType.ExportDataset when plan.Snapshot is not null => await services.GetRequiredService<EncSourceExecutor>().RunAsync(job, plan, token),
        ScheduledJobType.ExportDataset or ScheduledJobType.ValidateDataset => await services.GetRequiredService<EncMemberExecutor>().RunAsync(job, token),
        ScheduledJobType.PublishDataset => await services.GetRequiredService<PublicationExecutor>().RunAsync(job, plan, token),
        _ => throw new NotImplementedException("The Scheduler does not advertise this job type.")
    };

    /// <summary>Distinguishes a refused API connection from HTTP responses, timeouts and other transport failures.</summary>
    /// <param name="exception">Failure raised by the request or execution cycle.</param>
    /// <returns>Whether an HTTP request without a response was rejected at the socket level.</returns>
    private static bool IsApiConnectionRefused(Exception exception) {
        var isHttpFailure = false;
        for (Exception? current = exception; current is not null; current = current.InnerException) {
            if (current is HttpRequestException http) {
                if (http.StatusCode.HasValue)
                    return false;
                isHttpFailure = true;
            }
            if (isHttpFailure && current is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                return true;
        }
        return false;
    }

    /// <summary>Reports transport and exception classifications without logging raw messages that may contain connection credentials.</summary>
    /// <param name="exception">Failure to describe without exposing raw exception messages.</param>
    /// <returns>A sanitized diagnostic with an actionable explanation for a refused API connection.</returns>
    private string DescribeFailure(Exception exception) {
        if (IsApiConnectionRefused(exception))
            return $"Cannot connect to ProductCatalogue API at {settings.GetApiBaseUri()}. Connection refused. Verify that the API is running and listening on this address";
        var details = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException) {
            details.Add(current switch {
                HttpRequestException http => $"{http.GetType().Name} (HTTP {(int?)http.StatusCode}, {http.HttpRequestError})",
                SocketException socket => $"{socket.GetType().Name} ({socket.SocketErrorCode})",
                S100FC.ProductCatalogue.Archive.EncSourceArchiveDisabledException archive => archive.Message,
                _ => current.GetType().Name
            });
        }
        return string.Join(" -> ", details);
    }

    private async Task MaintainLeaseAsync(ClaimedJob job, TimeSpan remaining, CancellationTokenSource lifetime, CancellationToken stopToken, Func<bool> isFinalizing) {
        var started = Stopwatch.GetTimestamp();
        var heartbeat = TimeSpan.FromSeconds(settings.HeartbeatSeconds);
        var delay = Min(heartbeat, remaining / 3);
        while (!stopToken.IsCancellationRequested) {
            try {
                await Task.Delay(delay, stopToken);
                var renewal = await client.CheckAsync(job, renew: true, stopToken);
                if (stopToken.IsCancellationRequested)
                    return;
                if (renewal is null || renewal.LeaseLifetime <= TimeSpan.Zero) {
                    if (isFinalizing()) {
                        // No executor is running now. The receipt response, not a racing heartbeat, decides the outcome.
                        logger.LogDebug("Job lease renewal rejected during receipt submission. JobId: {JobId}.", job.JobId);
                        return;
                    }
                    logger.LogWarning("Job lease renewal rejected. JobId: {JobId}. Cancelling execution.", job.JobId);
                    await lifetime.CancelAsync();
                    return;
                }
                lifetime.CancelAfter(renewal.LeaseLifetime);
                delay = Min(heartbeat, renewal.LeaseLifetime / 3);
                logger.LogInformation("Job heartbeat renewed. JobId: {JobId}. JobType: {JobType}. Attempt: {Attempt}. Elapsed: {Elapsed}. LeaseLifetime: {LeaseLifetime}.",
                    job.JobId, job.JobType, job.Attempt, Stopwatch.GetElapsedTime(started), renewal.LeaseLifetime);
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested) {
                return;
            }
            catch (Exception exception) {
                if (stopToken.IsCancellationRequested)
                    return;
                // A connectivity error is not proof of a lease loss. The independently enforced deadline still applies.
                logger.LogWarning("Scheduler heartbeat could not be confirmed. JobId: {JobId}. Diagnostic: {Diagnostic}.",
                    job.JobId, DescribeFailure(exception));
                delay = Min(heartbeat, TimeSpan.FromSeconds(2));
            }
        }
    }

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;
}
