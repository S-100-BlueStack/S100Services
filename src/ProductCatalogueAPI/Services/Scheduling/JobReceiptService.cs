using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Artifacts;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Export;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Verifies results outside the write transaction, then commits the receipt and all dependent work atomically.</summary>
public sealed class JobReceiptService(WorkflowDatabase database, IS128Catalogue catalogue, JobService jobs, JobCompletionService completion,
    DetectionService detection, ExportService exports, DistributionService distribution, RegistrationService registration, ArtifactValidator validator)
{
    /// <summary>Confirm native evidence outside SQL, then recheck the original lease and current identities under lock.</summary>
    internal async Task<JobReceipt> CompleteAsync(Guid id, CompleteJobRequest request, string actor, CancellationToken token) {
        var digest = JobCompletionService.Digest(request);
        if (await database.Read(token, tx => tx.Jobs.Replay(id, request.Lease, actor, digest)) is { } known) return known;
        var job = await jobs.InspectLeaseAsync(id, request.Lease, actor, token);
        var count = new object?[] { request.Snapshot, request.Transfers, request.Changes, request.BathymetricChanges }.Count(x => x != null);
        Require(count == (job.JobType == CatalogueDataset ? 0 : 1));
        if (job.JobType == CatalogueDataset) await registration.VerifyRegistrationAsync(job, token);
        return await CommitAsync(id, request.Lease, actor, digest, token, async (tx, attempt) => {
            if (attempt.JobType is DetectENCChanges or DetectBathymetricSurfaceChanges) await detection.ApplyScanAsync(tx, attempt, request);
            else if (attempt.IsPublication && request.Transfers is { } outcomes) {
                // Transport may already be irreversible. Retain the outcome even if the configured profile changed.
                var package = await tx.Packages.Load(attempt.PackageId!.Value);
                Require(package.Identities.SequenceEqual(attempt.Plan.Candidates!));
                await distribution.RecordTransfersAsync(tx, package, attempt, outcomes);
            }
            else {
                Require(attempt.PackageId.HasValue);
                var package = await jobs.LoadVerifiedPackageAsync(tx, attempt, catalogue.Members);
                if (attempt.JobType == CatalogueDataset) {
                    if (attempt.Plan.Mode == SendToIcEncMode.Live) Require(Catalogue.Membership.Matches(package, catalogue.Members, true));
                    await RegistrationService.FinalizeRegistrationAsync(tx, attempt, package);
                }
                else if (attempt.Plan.Snapshot != null && request.Snapshot != null) await exports.ApplySnapshotAsync(tx, package, attempt, request.Snapshot);
                else throw new WorkflowConflict();
            }
        });
    }

    /// <summary>Validate the leased output before opening the write transaction. Replay compares the exact ordered file digests.</summary>
    internal async Task<JobReceipt> AcceptFilesAsync(Guid id, JobLease lease, string actor, bool? passed, IReadOnlyList<JobUpload> outputs, CancellationToken token) {
        var digest = JobCompletionService.Digest(new { passed, files = outputs.Select(x => new { x.Kind, x.FileName, x.Sha256 }) });
        if (await database.Read(token, tx => tx.Jobs.Replay(id, lease, actor, digest)) is { } known) return known;
        var job = await jobs.InspectLeaseAsync(id, lease, actor, token);
        var evidence = await validator.VerifyAsync(job, outputs, passed, token);

        return await CommitAsync(id, lease, actor, digest, token, async (tx, attempt) => {
            var package = await jobs.LoadVerifiedPackageAsync(tx, attempt, catalogue.Members);
            var candidate = attempt.CandidateId!.Value;
            foreach (var file in outputs) {
                var kind = file.Kind switch { "exchangeSet" => "ExchangeSet", "validationReport" => "ValidationReport", _ => file.Kind };
                await tx.Artifacts.Insert(Guid.NewGuid(), candidate, kind, new(file.FileName, file.Content, file.Sha256));
            }
            var validate = attempt.JobType == ExportDataset && attempt.Plan.Member!.Specification == "S101";
            var status = validate ? LifecycleStatus.Exported : passed == false ? LifecycleStatus.Error : LifecycleStatus.ReadyForDistribution;
            await tx.Packages.SaveResult(candidate, passed, status, evidence);
            if (validate) {
                var updated = await tx.Packages.Load(package.PackageId);
                await exports.EnqueueValidationAsync(tx, updated, updated.Primary);
            }
        });
    }

    /// <summary>Two results may finish verification together. Only the original live lease can commit domain changes.</summary>
    private Task<JobReceipt> CommitAsync(Guid id, JobLease lease, string actor, string digest, CancellationToken token, Func<WorkflowTransaction, Job, Task> apply) =>
        database.Write(token, async tx => {
            if (await tx.Jobs.Replay(id, lease, actor, digest) is { } replay) return replay;
            var job = await tx.Jobs.JobById(id);
            job.Check(lease, actor, await tx.Now());
            await apply(tx, job);
            return await completion.FinishAsync(tx, job, digest);
        });
}
