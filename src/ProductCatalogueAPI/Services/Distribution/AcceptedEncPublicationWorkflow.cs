using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ProductCatalogue.Contracts;
using Microsoft.Extensions.Options;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Services.Distribution;

/// <summary>Reads exact accepted revisions and finalizes SQL after observing the authoritative S-128 write.</summary>
public sealed class AcceptedEncPublicationWorkflow(ScheduledJobRepository jobs, IS128Catalogue catalogue, TimeProvider clock, IOptionsMonitor<SendToIcEncOptions> options)
{
    /// <summary>Checks whether the exact accepted package can be catalogued.</summary>
    internal async Task<bool> CanCatalogueAsync(string name, Guid packageId, CancellationToken token) => catalogue.IsAvailable &&
        await jobs.CatalogueEncAsync(name, packageId, options.CurrentValue.Mode == SendToIcEncMode.Simulation, enqueue: false, token) is not null;

    /// <summary>Queues or returns the current catalogue job without changing accepted candidates or contacting the distributor.</summary>
    internal Task<Guid?> CatalogueAsync(string name, Guid packageId, CancellationToken token) => catalogue.IsAvailable
        ? jobs.CatalogueEncAsync(name, packageId, options.CurrentValue.Mode == SendToIcEncMode.Simulation, enqueue: true, token)
        : Task.FromResult<Guid?>(null);

    /// <summary>Packages the leased publication metadata and binary inputs without JSON-encoding artifacts.</summary>
    internal async Task<Stream?> PrepareAsync(Guid id, JobLease lease, string sid, CancellationToken token) {
        var plan = await jobs.UseWorkflowAsync<AcceptedEncPublication>(id, lease, sid, ScheduledJobType.CatalogueDataset,
            (db, tx, payload) => ReadPublicationAsync(db, tx, payload, token), token);
        if (plan is null)
            return null;

        var path = Path.Combine(Path.GetTempPath(), $"catalogue-apply-{Guid.NewGuid():N}.zip");
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true)) {
                await using (var metadata = zip.CreateEntry("plan.json").Open())
                    await JsonSerializer.SerializeAsync(metadata, plan with { DatasetYaml = "", CompilerIndex = [], CatalogueSignature = [] }, cancellationToken: token);
                await using (var yaml = new StreamWriter(zip.CreateEntry("dataset.yaml").Open(), new UTF8Encoding(false)))
                    await yaml.WriteAsync(plan.DatasetYaml.AsMemory(), token);
                await using (var index = zip.CreateEntry("index").Open())
                    await index.WriteAsync(plan.CompilerIndex, token);
                await using (var signature = zip.CreateEntry("signature").Open())
                    await signature.WriteAsync(plan.CatalogueSignature, token);
            }
            output.Position = 0;
            return output;
        }
        catch {
            await output.DisposeAsync();
            throw;
        }
    }

    /// <summary>Commits the authoritative version observation, domain changes and job receipt together.</summary>
    internal Task<JobReceipt?> CompleteAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, lease, sid, ScheduledJobType.CatalogueDataset, async (db, tx, payload) => {
            var plan = await ReadPublicationAsync(db, tx, payload, token);
            if (plan is null)
                return false;

            var (s101, s57) = await catalogue.ReadFreshMappedEncVersionsAsync(plan.S101DatasetName, token);
            if (s101?.Edition != plan.S101Edition || s101.Update != plan.S101Update ||
                (plan.S57DatasetName is null ? s57 is not null :
                    !string.Equals(s57?.DatasetName, plan.S57DatasetName, StringComparison.OrdinalIgnoreCase) ||
                    s57?.Edition != plan.S57Edition || s57.Update != plan.S57Update))
                return false;

            await EncPackageAcknowledgementRepository.CompleteAsync(db, tx, plan, clock.GetUtcNow().UtcDateTime, token);
            return true;
        }, token);

    /// <summary>Rechecks acceptance after input download, before the Scheduler writes the ENC package to S-128.</summary>
    /// <param name="id">Catalogue job being verified.</param>
    /// <param name="lease">Worker lease for this attempt.</param>
    /// <param name="sid">Authenticated worker identity.</param>
    /// <param name="token">Cancels verification.</param>
    /// <returns>True only for a valid lease and the same accepted revisions and delivery mode.</returns>
    internal async Task<bool> IsCurrentAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        await jobs.UseWorkflowAsync<AcceptedEncWork>(id, lease, sid, ScheduledJobType.CatalogueDataset, async (db, tx, payload) => {
            var expected = ReadWork(payload);
            if (!ModePermits(expected.Mode)) return null;
            var current = await EncPackageAcknowledgementRepository.ReadAcceptedWorkAsync(db, tx, expected.PackageId, token);
            return current == expected ? current : null;
        }, token) is not null;

    /// <summary>Allows simulated application only while the API is explicitly configured for simulation.</summary>
    private Task<AcceptedEncPublication?> ReadPublicationAsync(SqlConnection db, SqlTransaction tx, string? payload, CancellationToken token) {
        var work = ReadWork(payload);
        if (!ModePermits(work.Mode))
            return Task.FromResult<AcceptedEncPublication?>(null);
        return EncPackageAcknowledgementRepository.GetPublicationAsync(db, tx, work, token);
    }

    private bool ModePermits(SendToIcEncMode mode) =>
        (mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation) &&
        (mode == SendToIcEncMode.Simulation) == (options.CurrentValue.Mode == SendToIcEncMode.Simulation);

    private static AcceptedEncWork ReadWork(string? payload) =>
        JsonSerializer.Deserialize<AcceptedEncWork>(payload ?? "{}")
        ?? throw new InvalidDataException("An accepted application job is missing its exact revision IDs.");
}
