using System.IO.Compression;
using System.Security.Authentication;
using FluentFTP;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Options;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;

namespace ProductCatalogue.Scheduler.Execution.Publication;

internal sealed class IcEncFtpsTransport(IOptionsMonitor<SendToIcEncOptions> options, ILogger<IcEncFtpsTransport> logger)
{
    internal async Task UploadAsync(PublicationInput delivery, Stream exchangeSet, CancellationToken cancellationToken) {
        var bathymetric = delivery.Specification == "S102";
        var settings = bathymetric ? options.Get(SendToIcEncOptions.BathymetricSectionName) : options.CurrentValue;
        if (settings.Mode != SendToIcEncMode.Live || delivery.Mode != SendToIcEncMode.Live)
            throw new InvalidOperationException("Live IC-ENC delivery is no longer configured.");

        EnsureConnectionConfigured(settings);

        // Extract only the exchange-set root. The S-57 build ZIP also contains working YAML.
        var root = delivery.Specification switch {
            "S57" => "ENC_ROOT/",
            "S101" or "S102" => "S100_ROOT/",
            _ => throw new NotSupportedException("Only S-57, S-101 and S-102 exchange sets can be sent.")
        };
        var remoteRoot = delivery.Specification switch {
            "S57" => settings.S57RemoteRoot,
            "S102" => settings.IntakeRoot,
            _ => settings.S101RemoteRoot
        };
        var stagingRoot = settings.StagingRoot;
        EnsureRemoteRoots(remoteRoot, stagingRoot);
        var datasetName = bathymetric ? ProductCatalogueAPI.Services.BathymetricSurfaces.BathymetricExchangeSet.DatasetStem(delivery.DatasetName) : delivery.DatasetName;
        if (datasetName.Length is < 1 or > 100 || datasetName.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not '_' and not '-'))
            throw new InvalidOperationException("The dataset name cannot be used as an IC-ENC remote path.");

        var target = $"{remoteRoot}/{datasetName}_{delivery.Edition}_{delivery.Update:000}";
        var staging = $"{stagingRoot}/{datasetName}_{delivery.DeliveryId:N}";
        using var archive = new ZipArchive(exchangeSet, ZipArchiveMode.Read, leaveOpen: true);
        var files = bathymetric
            ? ProductCatalogueAPI.Services.BathymetricSurfaces.BathymetricExchangeSet.GetFiles(archive, delivery.DatasetName)
                .Select(entry => (entry.FullName[root.Length..], entry)).ToList()
            : SelectFiles(archive, root);
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("Starting IC-ENC transfer. Dataset: {DatasetName}. Product: {Specification}. RemoteDirectory: {RemoteDirectory}. DeliveryId: {DeliveryId}",
            delivery.DatasetName, delivery.Specification, target, delivery.DeliveryId);
        using var client = new AsyncFtpClient(settings.Host!, settings.Username!, settings.Password!, settings.Port);
        client.Config.EncryptionMode = FtpEncryptionMode.Explicit;
        client.Config.DataConnectionEncryption = true;
        client.Config.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        // FluentFTP/.NET's normal certificate validation remains enabled.
        await client.Connect(cancellationToken);
        try {
            if (!await client.DirectoryExists(remoteRoot!, cancellationToken) ||
                !await client.DirectoryExists(stagingRoot!, cancellationToken) ||
                await client.DirectoryExists(target, cancellationToken) || await client.DirectoryExists(staging, cancellationToken) ||
                !await client.CreateDirectory(staging, false, cancellationToken))
                throw new IOException("The IC-ENC staging or intake directory is unavailable.");

            foreach (var (path, entry) in files) {
                var content = new byte[(int)entry.Length];
                using var source = entry.Open();
                await source.ReadExactlyAsync(content, cancellationToken);
                if (source.ReadByte() != -1)
                    throw new InvalidDataException("An exchange-set entry exceeds its declared length.");
                var remotePath = $"{staging}/{path}";
                var status = await client.UploadBytes(content, remotePath, FtpRemoteExists.Skip, createRemoteDir: true, token: cancellationToken);
                if (status != FtpStatus.Success || await client.GetFileSize(remotePath, token: cancellationToken) != entry.Length)
                    throw new IOException("The IC-ENC staged file failed its size check.");
            }

            // Transfer attempts are not repeatable once the receiver can see the directory.
            if (!await client.MoveDirectory(staging, target, FtpRemoteExists.Skip, cancellationToken))
                throw new IOException("IC-ENC could not confirm promotion to its intake.");

            logger.LogInformation("IC-ENC exchange set uploaded. Dataset: {DatasetName}. Product: {Specification}. RemoteDirectory: {RemoteDirectory}. Files: {FileCount}",
                delivery.DatasetName, delivery.Specification, target, files.Count);

        }
        finally {
            await client.Disconnect(CancellationToken.None);
        }
    }

    /// <summary>Checks the local configuration for both live ENC transfer capabilities, without contacting IC-ENC.</summary>
    /// <param name="settings">The current live transport settings.</param>
    /// <exception cref="InvalidOperationException">Required credentials or valid, disjoint directories are missing.</exception>
    internal static void EnsureConfigured(SendToIcEncOptions settings, bool bathymetric = false) {
        EnsureConnectionConfigured(settings);
        if (bathymetric) {
            EnsureRemoteRoots(settings.IntakeRoot, settings.StagingRoot);
            return;
        }
        EnsureRemoteRoots(settings.S57RemoteRoot, settings.StagingRoot);
        EnsureRemoteRoots(settings.S101RemoteRoot, settings.StagingRoot);
    }

    private static void EnsureConnectionConfigured(SendToIcEncOptions settings) {
        if (string.IsNullOrWhiteSpace(settings.Host) || settings.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(settings.Username) || string.IsNullOrWhiteSpace(settings.Password))
            throw new InvalidOperationException("Configure SendToIcEnc host, port and credentials on Scheduler for live delivery.");
    }

    private static void EnsureRemoteRoots(string? remoteRoot, string? stagingRoot) {
        if (!IsRemoteRoot(remoteRoot) || !IsRemoteRoot(stagingRoot) ||
            string.Equals(remoteRoot, stagingRoot, StringComparison.OrdinalIgnoreCase) ||
            stagingRoot!.StartsWith(remoteRoot + "/", StringComparison.OrdinalIgnoreCase) ||
            remoteRoot!.StartsWith(stagingRoot + "/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Set disjoint IC-ENC staging and intake directories on Scheduler.");
    }

    private static bool IsRemoteRoot(string? path) =>
        path is { Length: > 1 and <= 512 } && path[0] == '/' && path.Split('/').Skip(1).All(part => part.Length > 0 &&
            part is not ("." or "..") && part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'));

    private static List<(string Path, ZipArchiveEntry Entry)> SelectFiles(ZipArchive archive, string root) {
        var files = new List<(string Path, ZipArchiveEntry Entry)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in archive.Entries) {
            var name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(root, StringComparison.OrdinalIgnoreCase) || name.EndsWith('/') || name.EndsWith(".vld", StringComparison.OrdinalIgnoreCase))
                continue;
            var relative = name[root.Length..];
            if (relative.Split('/').Any(part => part is "" or "." or ".." || part.Contains(':') || part.Any(char.IsControl)) ||
                !names.Add(relative))
                throw new InvalidDataException("The exchange set contains an unsafe or duplicate path.");
            expanded = checked(expanded + entry.Length);
            if (expanded > 256L * 1024 * 1024 || files.Count >= 1000)
                throw new InvalidDataException("The expanded exchange set exceeds the supported size.");
            files.Add((relative, entry));
        }
        if (files.Count == 0)
            throw new InvalidDataException("The exchange set does not include its expected root.");
        return files;
    }
}
