using ProductCatalogue.Contracts;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogue.Contracts.ScheduledJobState;
using static ProductCatalogueAPI.Production.WorkflowConflict;

namespace ProductCatalogueAPI.Production;

public sealed partial class PackageWorkflow
{
    /// <summary>Commit one attempt and all its effects together. Recheck SQL time at the end of long receipts.</summary>
    private async Task<JobReceipt> Finish(Session sql, Job j, string digest, JobFailureCode? failure = null) {
        var state = j.CancellationRequested ? Cancelled : failure.HasValue ? FailureState(j.JobType, j.Attempt, j.MaxAttempts, failure.Value) : Succeeded;
        if (j.State == Running)
            Require(await sql.Exec("""
                UPDATE dbo.JobReceipt SET state=@state,result_hash=@digest,received_at_utc=SYSUTCDATETIME(),failure=@failure
                WHERE lease_id=@LeaseId AND received_at_utc IS NULL AND
                ((@expired=1 AND expires_at_utc<=SYSUTCDATETIME()) OR (@expired=0 AND expires_at_utc>SYSUTCDATETIME()))
                """, new { state, digest, failure, j.LeaseId, expired = failure == JobFailureCode.LeaseExpired }) == 1);
        await sql.Exec("""
            UPDATE dbo.Job SET state=@state,last_failure=@failure,finished_at_utc=CASE WHEN @state=0 THEN NULL ELSE SYSUTCDATETIME() END,
                available_at_utc=CASE WHEN @state=0 THEN DATEADD(second,@delay,SYSUTCDATETIME()) ELSE available_at_utc END
            WHERE job_id=@JobId
            """, new { j.JobId, state, failure, delay = Math.Min(Settings.RetryLimitSeconds, 5 << Math.Min(j.Attempt, 10)) });
        if (j.PackageId is Guid package) {
            if (state is Failed or Cancelled) {
                if (j.IsPublication) await MarkIncomplete(sql, j);
                else if (j.CandidateId != null)
                    await sql.Exec("UPDATE dbo.Candidate SET status=@status WHERE candidate_id=@CandidateId AND outcome IS NULL",
                        new { j.CandidateId, status = LifecycleStatus.Error });
                else if (j.JobType == ExportDataset)
                    await sql.Exec("UPDATE dbo.Package SET export_failed=1 WHERE package_id=@package", new { package });
            }
            await sql.Record(package, $"{j.JobType}.{state}", j.WorkerSid ?? "System");
        }
        return new(state);
    }

    internal Task<JobReceipt> Fail(Guid id, FailJobRequest request, string actor, CancellationToken token) => store.Run(token, async sql => {
        var digest = Hash(request);
        if (await sql.Replay(id, request.Lease, actor, digest) is { } replay) return replay;
        var job = await sql.JobById(id);
        job.Check(request.Lease, actor, await sql.Now(), true);
        Require(AcceptsFailure(job.JobType, request.Code));
        return await Finish(sql, job, digest, request.Code);
    });

    internal Task<bool> Cancel(Guid id, string actor, CancellationToken token) => store.Run(token, async sql => {
        var j = await sql.JobById(id);
        Require(j.JobType != CatalogueDataset && j.State is Pending or Running);
        await sql.Exec("UPDATE dbo.Job SET cancellation_requested=1 WHERE job_id=@id", new { id });
        j.CancellationRequested = true;
        if (j.State == Pending) await Finish(sql, j, "");
        if (j.PackageId is Guid package) await sql.Record(package, "Cancel", actor);
        return true;
    });

    internal Task<bool> Recover(CancellationToken token) => store.Run(token, async sql => {
        var ids = await sql.Rows<Guid>("""
            SELECT TOP(32) job_id FROM dbo.JobReceipt WHERE received_at_utc IS NULL AND expires_at_utc<=SYSUTCDATETIME()
            ORDER BY expires_at_utc
            """);
        foreach (var id in ids) await Finish(sql, await sql.JobById(id), Hash("expired"), JobFailureCode.LeaseExpired);
        return ids.Length > 0;
    });
    internal static bool AcceptsFailure(ScheduledJobType type, JobFailureCode failure) => failure switch {
        JobFailureCode.BathymetricInvalidSource or JobFailureCode.BathymetricProductionFailed or JobFailureCode.BathymetricValidationFailed or
        JobFailureCode.BathymetricValidatorUnavailable or JobFailureCode.BathymetricArtifactUploadFailed or JobFailureCode.BathymetricCancelled =>
            type == ScheduledJobType.ExportBathymetricSurface,
        JobFailureCode.CompilerUnavailable or JobFailureCode.ProductionFailed => type == ScheduledJobType.ExportDataset,
        JobFailureCode.ValidatorUnavailable => type == ScheduledJobType.ValidateDataset,
        JobFailureCode.TransferUncertain => type is PublishDataset or PublishBathymetricSurface,
        JobFailureCode.RegistrationUnavailable => type == ScheduledJobType.CatalogueDataset,
        JobFailureCode.ExecutionFailed or JobFailureCode.ExecutionNotImplemented or JobFailureCode.TransferInterrupted or
        JobFailureCode.ExecutionTimeout or JobFailureCode.InvalidSource or JobFailureCode.VersionConflict or JobFailureCode.ResultRejected => true,
        _ => false
    };
}

/// <summary>Expired work is resolved even when no Scheduler instance is polling.</summary>
internal sealed class LeaseRecovery(IServiceScopeFactory scopes, ILogger<LeaseRecovery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token) {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do {
            try {
                await using var scope = scopes.CreateAsyncScope();
                var workflow = scope.ServiceProvider.GetRequiredService<PackageWorkflow>();
                while (!token.IsCancellationRequested && await workflow.Recover(token)) { }
            }
            catch (Exception e) when (!token.IsCancellationRequested) {
                logger.LogWarning("Lease recovery deferred. FailureType {FailureType}.", e.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(token));
    }
}