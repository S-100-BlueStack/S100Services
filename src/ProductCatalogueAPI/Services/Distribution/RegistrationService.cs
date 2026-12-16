using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Checks S-128 evidence separately from the SQL transaction that finalizes accepted candidates.</summary>
public sealed class RegistrationService(WorkflowDatabase database, IS128Catalogue catalogue, JobService jobs, IHostEnvironment environment)
{
    internal Task<Guid> EnqueueAsync(WorkflowTransaction tx, PackageSnapshot package) {
        Require(package.Accepted && !package.Jobs.Any(attempt => attempt.JobType == CatalogueDataset));
        var mode = Enum.Parse<SendToIcEncMode>(package.Primary.Transfer!.Mode);
        return jobs.EnqueueAsync(tx, CatalogueDataset, new(package.Identities, Mode: mode), package.PackageId);
    }

    private static async Task<AcceptedBathymetricPublication> ReadBathymetricPlanAsync(WorkflowTransaction tx, ProductSnapshot product) {
        var candidate = product.Current!;
        var evidence = await tx.Packages.ReadEvidence(candidate.CandidateId);
        return new(product.DatasetName, candidate.CandidateId, product.Transfer!.DeliveryId, candidate.BaseEdition, candidate.Edition, candidate.SourceThroughUtc,
            Enum.Parse<SendToIcEncMode>(product.Transfer.Mode), evidence);
    }

    /// <summary>Package the accepted evidence for the authoritative writer, retaining both candidate identities.</summary>
    internal static async Task<byte[]> BuildBundleAsync(WorkflowTransaction tx, Job job, PackageSnapshot package, CancellationToken token) {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true)) {
            async Task Put(string name, byte[] bytes) {
                await using var target = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                await target.WriteAsync(bytes, token);
            }
            var candidate = package.Primary.Current!;
            if (package.Bathymetric) {
                var plan = await ReadBathymetricPlanAsync(tx, package.Primary);
                await Put("bathymetric-plan.json", JsonSerializer.SerializeToUtf8Bytes(plan));
                await Put("exchange.zip", await tx.Artifacts.ReadVerified(candidate.CandidateId, "ExchangeSet"));
                await Put("validation.vld", await tx.Artifacts.ReadVerified(candidate.CandidateId, "ValidationReport"));
            }
            else {
                var peer = package.Products.SingleOrDefault(x => x.Spec == "S57");
                var other = peer?.Current;
                var plan = new AcceptedEncPublication(package.PackageId, peer?.DatasetName, other?.Edition ?? 0, other?.Update ?? 0,
                    package.PackageName, candidate.Edition, candidate.Update, candidate.SourceThroughUtc.UtcDateTime, other?.BaseEdition ?? 0, other?.BaseUpdate ?? 0, candidate.BaseEdition, candidate.BaseUpdate) {
                    S101CandidateId = candidate.CandidateId,
                    S57CandidateId = other?.CandidateId ?? Guid.Empty,
                    S57DetectedAtUtc = other?.SourceThroughUtc.UtcDateTime ?? candidate.SourceThroughUtc.UtcDateTime,
                    Mode = job.Plan.Mode
                };
                await Put("plan.json", JsonSerializer.SerializeToUtf8Bytes(plan));
                await Put("dataset.yaml", Encoding.UTF8.GetBytes(await tx.Observations.Yaml(candidate.SnapshotId)));
                await Put("index", await tx.Artifacts.ReadVerified(candidate.CandidateId, "CompilerIndex"));
                await Put("signature", await tx.Artifacts.ReadVerified(candidate.CandidateId, "CatalogueSignature"));
            }
        }
        return buffer.ToArray();
    }

    /// <summary>Verify the separate native commit before finalizing SQL. Retrying uses the same identities and evidence.</summary>
    internal async Task VerifyRegistrationAsync(Job job, CancellationToken token) {
        if (job.Plan.Mode == SendToIcEncMode.Simulation) { Require(environment.IsDevelopment()); return; }
        Require(job.Plan.Mode == SendToIcEncMode.Live);
        var observed = await catalogue.ObserveAsync(token);
        var proof = await database.Read<(BathymetricRegistrationIdentity? Bathy, EncEvidence? Enc)>(token, async tx => {
            var package = await jobs.LoadVerifiedPackageAsync(tx, job, observed);
            Require(Membership.Matches(package, observed, true));
            if (package.Bathymetric) {
                var b = await ReadBathymetricPlanAsync(tx, package.Primary);
                return (new(b.CandidateId, b.DeliveryId, b.DatasetName, b.PublishedEdition, b.Edition, b.ThroughUtc, (int)b.Mode,
                    b.Evidence.Metadata.IssueDate, b.Evidence.Metadata.NotForNavigation, b.Evidence.ExchangeSha256, b.Evidence.ReportSha256), null);
            }
            var candidate = package.Primary.Current!;
            Task<string> Digest(string kind) => tx.Artifacts.Digest(candidate.CandidateId, kind);
            return (null, new(candidate.CandidateId, package.Products.SingleOrDefault(x => x.Spec == "S57")?.CurrentCandidateId ?? Guid.Empty, package.PackageName,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(await tx.Observations.Yaml(candidate.SnapshotId)))), await Digest("CompilerIndex"), await Digest("CatalogueSignature")));
        });
        Require(proof.Bathy != null ? await catalogue.HasBathymetricRegistrationAsync(proof.Bathy, token) : await catalogue.HasEncRegistrationAsync(proof.Enc!, token));
    }

    internal static async Task FinalizeRegistrationAsync(WorkflowTransaction tx, Job job, PackageSnapshot package) {
        var live = job.Plan.Mode == SendToIcEncMode.Live;
        await tx.Packages.Record(package.PackageId, live ? "Catalogued" : "Simulated", job.WorkerSid!);
        foreach (var x in package.Products) {
            var candidate = x.Current!;
            if (live) await tx.Packages.AdvancePublishedVersion(candidate);
            await tx.Packages.Retire(x, live ? CandidateOutcome.Catalogued : CandidateOutcome.Simulated);
        }
        var through = package.Products.Min(x => x.Current!.SourceThroughUtc);
        await tx.Observations.ClearThrough(package.PackageId, through);
        if (live) {
            var replay = package.Bathymetric || package.Products.All(x => x.Current!.SourceThroughUtc == through) ? (DateTimeOffset?)null : through;
            await tx.Packages.CompleteRegistration(package.PackageId, replay);
        }
        else if (package.Bathymetric) {
            // Preserve a replay boundary without looping simulated production on every scan.
            await tx.Observations.SetReplay(package.PackageId, through);
        }
    }
}
