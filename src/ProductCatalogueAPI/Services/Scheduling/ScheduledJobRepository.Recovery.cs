using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Recovers abandoned attempts independently of capability polling and catalogue availability.</summary>
internal sealed class JobLeaseRecovery(IServiceScopeFactory scopes, ILogger<JobLeaseRecovery> logger) : BackgroundService
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do {
            try {
                await using var scope = scopes.CreateAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<ScheduledJobRepository>().RecoverExpiredAsync(stoppingToken);
                if (count > 0) logger.LogInformation("Recovered {Count} expired job leases.", count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) {
                logger.LogWarning("Job lease recovery will retry on the next tick. Failure {FailureType}.", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed partial class ScheduledJobRepository
{
    /// <summary>Resolves a bounded page in separate transactions. Selection grants no ownership.</summary>
    /// <param name="token">Cancels between attempts or rolls back the current resolution.</param>
    /// <returns>Number of expired attempts committed by this API instance.</returns>
    internal async Task<int> RecoverExpiredAsync(CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        var expired = await db.QueryAsync<JobRow>(new CommandDefinition("""
            SELECT TOP (32) job_id AS JobId, operation_id AS OperationId, lease_id AS LeaseId
            FROM dbo.Job WHERE finished_at_utc IS NULL AND state = 1 AND lease_expires_at_utc <= SYSUTCDATETIME()
            ORDER BY lease_expires_at_utc, job_id;
            """, cancellationToken: token));
        var count = 0;
        foreach (var candidate in expired) {
            try {
                await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
                var job = await LockJobAsync(db, tx, candidate.JobId, token);
                if (job is not { State: ScheduledJobState.Running } || job.OperationId != candidate.OperationId || job.LeaseId != candidate.LeaseId)
                    continue;
                var now = await UtcNowAsync(db, tx, token);
                if (job.LeaseExpiresAtUtc > now) continue;
                await ResolveAttemptAsync(db, tx, job, now, ExpiryState(job), ExpiredReceipt, JobFailureCode.LeaseExpired, token);
                await tx.CommitAsync(CancellationToken.None);
                count++;
            }
            catch (SqlException error) when (!token.IsCancellationRequested) {
                logger.LogWarning("Lease recovery deferred for {JobId}. SQL error {Number}.", candidate.JobId, error.Number);
            }
        }
        return count;
    }

    /// <summary>Both publication paths can have irreversible effects before the receipt arrives.</summary>
    private static bool IsPublication(ScheduledJobType type) => type is ScheduledJobType.PublishDataset or ScheduledJobType.PublishBathymetricSurface;

    /// <summary>Honours cancellation and never retries a potentially completed transfer.</summary>
    private static ScheduledJobState ExpiryState(JobRow job) => job.CancellationRequested ? ScheduledJobState.Cancelled :
        IsPublication(job.JobType) ? ScheduledJobState.Failed : GetFailureState(job.Attempt, job.MaxAttempts, JobFailureCode.LeaseExpired);

    /// <summary>Restricts worker classifications to their execution boundary. Only SQL time establishes expiry.</summary>
    internal static bool AcceptsFailure(ScheduledJobType type, JobFailureCode failure) => failure switch {
        JobFailureCode.BathymetricInvalidSource or JobFailureCode.BathymetricProductionFailed or JobFailureCode.BathymetricValidationFailed or
        JobFailureCode.BathymetricValidatorUnavailable or JobFailureCode.BathymetricArtifactUploadFailed or JobFailureCode.BathymetricCancelled =>
            type == ScheduledJobType.ExportBathymetricSurface,
        JobFailureCode.CompilerUnavailable or JobFailureCode.ProductionFailed => type == ScheduledJobType.ExportDataset,
        JobFailureCode.ValidatorUnavailable => type == ScheduledJobType.ValidateDataset,
        JobFailureCode.TransferUncertain => IsPublication(type),
        JobFailureCode.RegistrationUnavailable => type == ScheduledJobType.ApplyAcceptedDataset,
        JobFailureCode.ExecutionFailed or JobFailureCode.ExecutionNotImplemented or JobFailureCode.TransferInterrupted or
        JobFailureCode.ExecutionTimeout or JobFailureCode.InvalidSource or JobFailureCode.VersionConflict or JobFailureCode.ResultRejected => true,
        _ => false
    };
}
