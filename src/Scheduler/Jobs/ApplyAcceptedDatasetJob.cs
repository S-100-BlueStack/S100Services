using System.IO.Compression;
using System.Text.Json;
using ArcGIS.Core.Data;
using ProductCatalogue.Contracts;
using S100FC.ProductCatalogue;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Writes accepted ENC pairs to S-128 using the Scheduler's dedicated writer account.</summary>
internal sealed class ApplyAcceptedDatasetJob(ProductCatalogueClient client, IConfiguration configuration, ILogger<ApplyAcceptedDatasetJob> logger, IHostEnvironment environment) : IDisposable
{
    private IProductManager? _manager;

    /// <summary>Connects the writer only on Scheduler instances that explicitly enable finalization.</summary>
    internal async Task InitializeAsync() {
        var path = configuration["Connections:S128PublicationConnection"];
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Connections:S128PublicationConnection is missing or empty. Configure the Scheduler's publication connection explicitly.");
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Connections:S128PublicationConnection must be a fully qualified geodatabase connection path.");
        var uri = new Uri(path);
        _manager = await ProductManagerGDB.CreateInstanceAsync(() =>
            string.Equals(Path.GetExtension(path), ".gdb", StringComparison.OrdinalIgnoreCase)
                ? new Geodatabase(new FileGeodatabaseConnectionPath(uri))
                : new Geodatabase(new DatabaseConnectionFile(uri)), "Scheduler publication");
    }

    /// <summary>Applies exactly the accepted revisions supplied by the leased job.</summary>
    internal async Task<JobExecutionResult?> RunAsync(ClaimedJob job, CancellationToken token) {
        var writer = _manager?.ElectronicProductManager ?? throw new InvalidOperationException("The S-128 publication writer is unavailable.");
        var path = Path.Combine(Path.GetTempPath(), $"catalogue-apply-{job.Lease.LeaseId:N}.zip");
        try {
            logger.LogInformation("Downloading accepted publication input. JobId: {JobId}.", job.JobId);
            await client.DownloadInputAsync(job, path, token);
            using var zip = ZipFile.OpenRead(path);
            AcceptedEncPublication plan;
            await using (var metadata = OpenEntry(zip, "plan.json", 64 * 1024))
                plan = await JsonSerializer.DeserializeAsync<AcceptedEncPublication>(metadata, cancellationToken: token)
                    ?? throw new InvalidDataException("The authoritative application plan is missing.");
            var mode = configuration.GetValue<SendToIcEncMode>("SendToIcEnc:Mode");
            if (plan.Mode == SendToIcEncMode.Simulation || mode == SendToIcEncMode.Simulation)
                PublicationJob.EnsureMode(plan.Mode, mode, environment.IsDevelopment());
            using var yaml = new StreamReader(OpenEntry(zip, "dataset.yaml", 256 * 1024 * 1024));
            var datasetYaml = await yaml.ReadToEndAsync(token);
            var index = await ReadBytesAsync(zip, "index", token);
            var signature = await ReadBytesAsync(zip, "signature", token);

            if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 })
                return null;
            logger.LogInformation("Applying accepted revisions to S-128. JobId: {JobId}. PackageId: {PackageId}. S101DatasetName: {S101DatasetName}. Mode: {Mode}.", job.JobId, plan.PackageId, plan.S101DatasetName, plan.Mode);
            await writer.PublishAcceptedEncPackageAsync(new(plan.PackageId, plan.S57DatasetName, plan.S57Edition, plan.S57Update,
                plan.S101DatasetName, plan.S101Edition, plan.S101Update, plan.DetectedAtUtc, datasetYaml, index, signature,
                (plan.S57BaseEdition, plan.S57BaseUpdate, plan.S101BaseEdition, plan.S101BaseUpdate)) {
                S57DetectedAtUtc = plan.S57DetectedAtUtc
            }, token);
            logger.LogInformation("S-128 application completed. JobId: {JobId}.", job.JobId);
            return new(Request: new(job.Lease));
        }
        finally {
            try { File.Delete(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                logger.LogWarning("Application input could not be removed. JobId: {JobId}. FailureType: {FailureType}.",
                    job.JobId, exception.GetType().Name);
            }
        }
    }

    private static Stream OpenEntry(ZipArchive zip, string name, long limit) =>
        zip.GetEntry(name) is { Length: > 0 } entry && entry.Length <= limit
            ? entry.Open() : throw new InvalidDataException($"Application input {name} is missing or oversized.");

    private static async Task<byte[]> ReadBytesAsync(ZipArchive zip, string name, CancellationToken token) {
        await using var input = OpenEntry(zip, name, 64 * 1024 * 1024);
        using var output = new MemoryStream();
        await input.CopyToAsync(output, token);
        return output.ToArray();
    }

    /// <inheritdoc/>
    public void Dispose() => (_manager as IDisposable)?.Dispose();
}
