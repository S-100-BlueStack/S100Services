using System.IO.Compression;
using System.Security.Cryptography;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using System.Text.Json;
using ArcGIS.Core.Data;
using ProductCatalogue.Contracts;
using S100FC.ProductCatalogue;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Writes accepted ENC pairs and standalone bathymetric products to S-128 using the Scheduler's dedicated writer account.</summary>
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
            if (zip.GetEntry("bathymetric-plan.json") is not null)
                return await ApplyBathymetryAsync(job, writer, zip, token);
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

    /// <summary>Checks the exact accepted S-102 inputs before writing authoritative catalogue metadata.</summary>
    private async Task<JobExecutionResult?> ApplyBathymetryAsync(ClaimedJob job, IElectronicProductManager writer, ZipArchive zip, CancellationToken token) {
        if (zip.Entries.Count != 3 || zip.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count() != 3)
            throw new InvalidDataException("Invalid S-102 application bundle.");
        AcceptedBathymetricPublication plan;
        await using (var metadata = OpenEntry(zip, "bathymetric-plan.json", 64 * 1024))
            plan = await JsonSerializer.DeserializeAsync<AcceptedBathymetricPublication>(metadata, cancellationToken: token)
                ?? throw new InvalidDataException("The S-102 application plan is missing.");
        if (plan.Evidence?.Metadata is not { } registration)
            throw new InvalidDataException("Verified S-102 registration metadata is missing.");
        var identity = new BathymetricRegistrationIdentity(plan.RevisionId, plan.DeliveryId, plan.DatasetName, plan.PublishedEdition,
            plan.Edition, plan.ThroughUtc, (int)plan.Mode, registration.IssueDate, registration.NotForNavigation,
            plan.Evidence.ExchangeSha256, plan.Evidence.ReportSha256);
        if (!identity.IsValid()) throw new InvalidDataException("Invalid S-102 application identity.");
        var mode = configuration.GetValue<SendToIcEncMode>("BathymetricSurfaceDelivery:Mode");
        if (plan.Mode == SendToIcEncMode.Simulation || mode == SendToIcEncMode.Simulation)
            PublicationJob.EnsureMode(plan.Mode, mode, environment.IsDevelopment());
        await using var exchange = new MemoryStream();
        await using (var input = OpenEntry(zip, "exchange.zip", 256L * 1024 * 1024))
            await input.CopyToAsync(exchange, token);
        exchange.Position = 0;
        if (Convert.ToHexString(await SHA256.HashDataAsync(exchange, token)) != identity.ExchangeSha256)
            throw new InvalidDataException("S-102 exchange set integrity check failed.");
        exchange.Position = 0;
        using (var exchangeZip = new ZipArchive(exchange, ZipArchiveMode.Read, leaveOpen: true))
            if (await BathymetricExchangeSet.ReadEditionAsync(exchangeZip, plan.DatasetName, token) != plan.Edition)
                throw new InvalidDataException("S-102 application edition differs from the accepted edition.");
        await using (var report = OpenEntry(zip, "validation.vld", 32L * 1024 * 1024))
            if (Convert.ToHexString(await SHA256.HashDataAsync(report, token)) != identity.ReportSha256)
                throw new InvalidDataException("S-102 validation evidence integrity check failed.");
        if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 }) return null;
        logger.LogInformation("Applying accepted S-102 revision. JobId: {JobId}. DatasetName: {DatasetName}. Edition: {Edition}.", job.JobId, plan.DatasetName, plan.Edition);
        await writer.PublishAcceptedBathymetricAsync(identity, token);
        return new(Request: new(job.Lease));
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
