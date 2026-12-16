using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using static ProductCatalogue.Contracts.ScheduledJobState;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Closes attempts and applies cancellation, bounded retry and expiry rules without repeating a prepared handoff.</summary>
public sealed class JobCompletionService(WorkflowDatabase database, IOptions<ScheduledJobOptions> options)
{
    /// <summary>Commit one attempt and all its effects together. Recheck SQL time at the end of long receipts.</summary>
    internal async Task<JobReceipt> FinishAsync(WorkflowTransaction tx, Job attempt, string digest, JobFailureCode? failure = null) {
        var state = attempt.CancellationRequested ? Cancelled : failure.HasValue ? RetryPolicy.FailureState(attempt.JobType, attempt.Attempt, attempt.MaxAttempts, failure.Value) : Succeeded;
        if (attempt.State == Running)
            Require(await tx.Jobs.CloseAttempt(attempt.LeaseId, state, digest, failure) == 1);
        var delay = Math.Min(options.Value.RetryLimitSeconds, 5 << Math.Min(attempt.Attempt, 10));
        await tx.Jobs.SetResult(attempt.JobId, state, failure, delay);
        if (attempt.PackageId is Guid package) {
            if (state is Failed or Cancelled) {
                if (attempt.IsPublication) {
                    var status = attempt.Prepared ? LifecycleStatus.InTransit : LifecycleStatus.ReadyForDistribution;
                    var delivery = attempt.Prepared ? DeliveryState.Uncertain : DeliveryState.Absent;
                    await tx.Deliveries.MarkIncomplete(attempt.JobId, status, delivery);
                }
                else if (attempt.CandidateId is Guid candidate)
                    await tx.Packages.SetStatus(candidate, LifecycleStatus.Error);
                else if (attempt.JobType == ExportDataset)
                    await tx.Packages.SetExportFailure(package, true);
            }
            await tx.Packages.Record(package, $"{attempt.JobType}.{state}", attempt.WorkerSid ?? "System");
        }
        return new(state);
    }

    internal Task<JobReceipt> FailAsync(Guid id, FailJobRequest request, string actor, CancellationToken token) => database.Write(token, async tx => {
        var digest = Digest(request);
        if (await tx.Jobs.Replay(id, request.Lease, actor, digest) is { } replay) return replay;
        var job = await tx.Jobs.JobById(id);
        job.Check(request.Lease, actor, await tx.Now(), true);
        Require(RetryPolicy.AcceptsFailure(job.JobType, request.Code));
        return await FinishAsync(tx, job, digest, request.Code);
    });

    internal Task<bool> CancelAsync(Guid id, string actor, CancellationToken token) => database.Write(token, async tx => {
        var attempt = await tx.Jobs.JobById(id);
        Require(attempt.JobType != CatalogueDataset && attempt.State is Pending or Running);
        await tx.Jobs.Cancel(id);
        attempt.CancellationRequested = true;
        if (attempt.State == Pending) await FinishAsync(tx, attempt, "");
        if (attempt.PackageId is Guid package) await tx.Packages.Record(package, "Cancel", actor);
        return true;
    });

    internal Task<bool> RecoverExpiredAsync(CancellationToken token) => database.Write(token, async tx => {
        var ids = await tx.Jobs.Expired();
        foreach (var id in ids) await FinishAsync(tx, await tx.Jobs.JobById(id), Digest("expired"), JobFailureCode.LeaseExpired);
        return ids.Length > 0;
    });

    /// <summary>Receipt replay uses the same canonical JSON serialization for all attempt outcomes.</summary>
    internal static string Digest(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
