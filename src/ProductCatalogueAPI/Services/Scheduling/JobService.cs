using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Distribution;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Queues work inside the caller’s transaction and verifies claims against current membership and lease ownership.</summary>
public sealed class JobService(WorkflowDatabase database, IS128Catalogue catalogue, IOptions<ScheduledJobOptions> options,
    IOptionsMonitor<SendToIcEncOptions> profiles, IHostEnvironment environment)
{
    private ScheduledJobOptions Settings => options.Value;

    internal Task<ScheduledJobStatus[]> ListAsync(Guid? id, bool active, string? package, string? dataset, Guid? candidate, CancellationToken token) =>
        database.Read(token, tx => tx.Jobs.Status(id, active, package, dataset, candidate));

    internal async Task<Guid> EnqueueAsync(WorkflowTransaction tx, ScheduledJobType type, JobPlan plan, Guid? package = null, Guid? candidate = null, Guid? operation = null) {
        var id = Guid.NewGuid();
        var budget = type is PublishDataset or PublishBathymetricSurface ? 1 : Settings.MaxAttempts;
        await tx.Jobs.Insert(id, operation ?? Guid.NewGuid(), type, plan, package, candidate, budget);
        return id;
    }

    /// <summary>A repeated claim request can recover its own unexpired lease but cannot consume another attempt.</summary>
    internal Task<ClaimedJob?> ClaimAsync(ClaimJobRequest request, string actor, CancellationToken token) =>
        database.Write<ClaimedJob?>(token, async tx => {
            if (!catalogue.IsAvailable) throw new CatalogueUnavailableException();
            var id = await tx.Jobs.Claim(request, actor, Settings.LeaseSeconds);
            if (id == null) return null;
            var job = await tx.Jobs.JobById(id.Value);
            var now = await tx.Now();
            Require(job.JobType == request.Capability && job.InstanceId == request.InstanceId && job.WorkerSid == actor &&
                job.State == ScheduledJobState.Running && job.ExpiresAtUtc > now &&
                await tx.Jobs.ClaimRequest(job.LeaseId) == request.RequestId);
            return new(job.JobId, job.JobType, job.Lease, job.ExpiresAtUtc - now, job.Attempt) { EncMember = job.Plan.Member };
        });

    /// <summary>Bind the job to its current candidates, authoritative mapping and published base.</summary>
    internal async Task<PackageSnapshot> LoadVerifiedPackageAsync(WorkflowTransaction tx, Job job, IReadOnlyList<CatalogueMember> members) {
        var package = await tx.Packages.Load(job.PackageId!.Value);
        Require(package.CompleteMembership && !package.Held && (Membership.Matches(package, members) || job.JobType == CatalogueDataset && Membership.Matches(package, members, true)));
        if (job.Plan.Candidates != null) Require(package.Identities.SequenceEqual(job.Plan.Candidates));
        if (job.CandidateId is Guid id) {
            var candidate = package.Products.SingleOrDefault(x => x.CurrentCandidateId == id)?.Current;
            Require(candidate != null && (job.JobType == ValidateDataset ? candidate.Status == LifecycleStatus.Validating : candidate.Status == LifecycleStatus.Exporting));
        }
        if (job.JobType == CatalogueDataset) Require(package.Accepted && package.Primary.Transfer!.Mode == job.Plan.Mode.ToString());
        if (job.IsPublication) Require(package.ConsistentCandidates && profiles.ModeFor(package) == job.Plan.Mode && (job.Plan.Mode == SendToIcEncMode.Live ||
            job.Plan.Mode == SendToIcEncMode.Simulation && environment.IsDevelopment()));
        return package;
    }

    internal Task<Job> InspectLeaseAsync(Guid id, JobLease lease, string actor, CancellationToken token) => database.Read(token, async tx => {
        var job = await tx.Jobs.JobById(id);
        job.Check(lease, actor, await tx.Now());
        return job;
    });

    /// <summary>Renewal is SQL-only. Irreversible handoff requires a unique preparation and fresh catalogue verification.</summary>
    internal async Task<JobLeaseStatus> VerifyAsync(Guid id, VerifyJobRequest request, string actor, CancellationToken token) {
        IReadOnlyList<CatalogueMember>? fresh = null;
        if (!request.Renew && (await InspectLeaseAsync(id, request.Lease, actor, token)).IsPublication)
            fresh = await catalogue.ObserveAsync(token);
        return await database.Write(token, async tx => {
            var attempt = await tx.Jobs.JobById(id);
            attempt.Check(request.Lease, actor, await tx.Now());
            if (request.Renew) {
                Require(!request.Prepare);
                await tx.Jobs.Renew(attempt.LeaseId, Settings.LeaseSeconds);
                return new JobLeaseStatus(TimeSpan.FromSeconds(Settings.LeaseSeconds));
            }
            if (attempt.PackageId != null) await LoadVerifiedPackageAsync(tx, attempt, fresh ?? catalogue.Members);
            if (attempt.IsPublication && request.Prepare) {
                Require(!attempt.Prepared);
                await tx.Jobs.Prepare(id);
            }
            else if (attempt.IsPublication) Require(attempt.Prepared);
            var left = attempt.ExpiresAtUtc - await tx.Now();
            Require(left > TimeSpan.Zero);
            return new JobLeaseStatus(left) {
                Scan = attempt.Plan.Scan,
                BathymetricScan = attempt.Plan.BathyScan,
                BathymetricExport = attempt.Plan.Producer,
                Snapshot = attempt.Plan.Snapshot,
                Publication = request.Prepare ? attempt.Plan.Publication : null
            };
        });
    }
}
