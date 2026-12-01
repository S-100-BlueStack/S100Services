using System.IO.Compression;
using System.Security.Authentication;
using FluentFTP;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.BathymetricSurfaces;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Stages the bathymetric payload outside the provider intake before remote promotion.</summary>
internal static class BathymetricFtpsTransport
{
    /// <summary>Stages a complete exchange set outside the intake and promotes it after verifying file sizes.</summary>
    /// <param name="settings">Validated bathymetric FTPS profile.</param>
    /// <param name="datasetName">Dataset used to verify the archive identity and construct the remote path.</param>
    /// <param name="deliveryId">Durable submission identifier used in remote paths.</param>
    /// <param name="exchangeSet">ZIP produced and validated by the external export process.</param>
    /// <param name="token">Cancels network operations and entry reads.</param>
    /// <returns>A task that completes once the server reports that promotion succeeded.</returns>
    /// <exception cref="IOException">The staging or intake directory is unavailable, or transfer verification fails.</exception>
    internal static async Task UploadAsync(BathymetricSurfaceDeliveryOptions settings, string datasetName, Guid deliveryId, Stream exchangeSet, CancellationToken token) {
        if (string.IsNullOrEmpty(datasetName) || datasetName.Length > 64 ||
            BathymetricExchangeSet.DatasetStem(datasetName).Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_')))
            throw new InvalidDataException("The dataset name cannot be used as an FTP path.");
        using var zip = new ZipArchive(exchangeSet, ZipArchiveMode.Read, leaveOpen: true);
        var files = BathymetricExchangeSet.GetFiles(zip, datasetName);

        var directory = $"{datasetName}_{deliveryId:N}";
        var stagingPath = $"{settings.StagingRoot}/{directory}";
        var targetPath = $"{settings.IntakeRoot}/{directory}";
        using var client = new AsyncFtpClient(settings.Host!, settings.Username!, settings.Password!, settings.Port);
        client.Config.EncryptionMode = FtpEncryptionMode.Explicit;
        client.Config.DataConnectionEncryption = true;
        client.Config.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        await client.Connect(token);

        if (!await client.DirectoryExists(settings.StagingRoot!, token) || !await client.DirectoryExists(settings.IntakeRoot!, token)
            || await client.DirectoryExists(stagingPath, token) || await client.DirectoryExists(targetPath, token)
            || !await client.CreateDirectory(stagingPath, false, token))
            throw new IOException("The bathymetric FTPS staging or intake path is unavailable.");

        foreach (var file in files) {
            // FluentFTP needs a known length. Read into a bounded seekable buffer after the aggregate ZIP size check.
            var bytes = new byte[(int)file.Length];
            using var entry = file.Open();
            await entry.ReadExactlyAsync(bytes, token);
            if (entry.ReadByte() != -1)
                throw new InvalidDataException("An exchange-set entry exceeds its declared length.");

            var remotePath = $"{stagingPath}/{file.FullName}";
            var status = await client.UploadBytes(bytes, remotePath, FtpRemoteExists.Skip, true, token: token);
            if (status != FtpStatus.Success || await client.GetFileSize(remotePath, token: token) != file.Length)
                throw new IOException("A bathymetric exchange-set file could not be verified after transfer.");
        }

        if (!await client.MoveDirectory(stagingPath, targetPath, FtpRemoteExists.Skip, token))
            throw new IOException("The bathymetric exchange set could not be promoted to the intake.");
    }
}
