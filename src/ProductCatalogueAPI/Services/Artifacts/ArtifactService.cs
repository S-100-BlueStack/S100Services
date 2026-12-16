using System.Security.Cryptography;
using System.Text;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Scheduling;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Artifacts;

/// <summary>Manages candidate attachments and supplies immutable, lease-bound job inputs.</summary>
public sealed class ArtifactService(WorkflowDatabase database, IS128Catalogue catalogue, JobService jobs)
{
    internal Task<CandidateArtifact[]> ListAsync(string datasetName, CancellationToken token) =>
        database.Read(token, tx => tx.Artifacts.List(datasetName));

    internal async Task<StoredArtifact?> DownloadAsync(Guid artifactId, CancellationToken token) {
        var file = await database.Read(token, tx => tx.Artifacts.Download(artifactId));
        file?.VerifiedContent();
        return file;
    }

    /// <summary>Only operator attachments may change. The first handoff reservation permanently freezes them.</summary>
    internal Task<Guid> ChangeSupportingFileAsync(string name, string actor, Guid? remove, string? fileName, byte[]? content, CancellationToken token) =>
        database.Write(token, async tx => {
            var id = await tx.Packages.PackageFor(name) ?? throw new WorkflowConflict();
            var package = await tx.Packages.Load(id);
            Require(!package.Held && !package.CatalogueConflict && !package.Protected && package.Jobs.Count == 0 &&
                Membership.Matches(package, catalogue.Members));
            var product = package.Products.Single(x => x.DatasetName.Equals(name, StringComparison.OrdinalIgnoreCase));
            var candidate = product.Current ?? throw new WorkflowConflict();
            Require(candidate.Status is LifecycleStatus.ReadyForDistribution or LifecycleStatus.Error && candidate.Deliveries.Length == 0);
            var artifact = remove ?? Guid.NewGuid();
            if (remove != null)
                Require(await tx.Artifacts.RemoveSupportingFile(artifact, candidate.CandidateId) == 1);
            else {
                Require(JobUpload.SafeName(fileName) && content is { Length: > 0 and <= 8388608 });
                await tx.Artifacts.Insert(artifact, candidate.CandidateId, "SupportingFile",
                    new(fileName!, content!, Convert.ToHexString(SHA256.HashData(content!))));
            }
            await tx.Packages.Record(id, remove.HasValue ? "SupportingFileRemoved" : "SupportingFileAdded", actor, product.ProductId);
            return artifact;
        });

    /// <summary>Only the assigned worker can obtain immutable input, including a delivery-specific exchange set.</summary>
    internal Task<byte[]> GetJobInputAsync(Guid id, JobInputRequest request, string actor, CancellationToken token) => database.Read(token, async tx => {
        var job = await tx.Jobs.JobById(id);
        job.Check(request.Lease, actor, await tx.Now());
        Require(job.PackageId != null);
        var package = await jobs.LoadVerifiedPackageAsync(tx, job, catalogue.Members);
        if (job.IsPublication) {
            Require(job.Prepared && request.DeliveryId.HasValue);
            var transfer = job.Plan.Publication!.SingleOrDefault(t => t.DeliveryId == request.DeliveryId) ?? throw new WorkflowConflict();
            return await tx.Artifacts.ReadVerified(transfer.CandidateId, "ExchangeSet");
        }
        Require(request.DeliveryId == null);
        if (job.Plan.Member is { } member)
            return job.JobType == ValidateDataset ? await tx.Artifacts.ReadVerified(member.CandidateId, "ExchangeSet", member.ExchangeSetId)
                : Encoding.Unicode.GetBytes(await tx.Observations.Yaml(member.SnapshotId));
        Require(job.JobType == CatalogueDataset);
        return await RegistrationService.BuildBundleAsync(tx, job, package, token);
    });
}
