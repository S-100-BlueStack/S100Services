using System.IO.Compression;
using System.Security.Authentication;
using FluentFTP;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Options;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;

namespace ProductCatalogue.Scheduler.Jobs;

internal sealed class IcEncFtpsTransport(IOptionsMonitor<SendToIcEncOptions> options, ILogger<IcEncFtpsTransport> logger)
{
    internal async Task UploadAsync(PublicationInput delivery, Stream exchangeSet, CancellationToken cancellationToken) {
        var settings = options.CurrentValue;
        if (settings.Mode != SendToIcEncMode.Live || delivery.Mode != SendToIcEncMode.Live)
            throw new InvalidOperationException("Live IC-ENC delivery is no longer configured.");

        // Extract only the exchange-set root. The S-57 build ZIP also contains working YAML.
        var root = delivery.Specification switch {
            "S57" => "ENC_ROOT/",
            "S101" => "S100_ROOT/",
            _ => throw new NotSupportedException("Only S-57 and S-101 exchange sets can be sent.")
        };
        var remoteRoot = delivery.Specification == "S57" ? settings.S57RemoteRoot : settings.S101RemoteRoot;
        var stagingRoot = settings.StagingRoot;
        if (!IsRemoteRoot(remoteRoot) || !IsRemoteRoot(stagingRoot) ||
            string.Equals(remoteRoot, stagingRoot, StringComparison.OrdinalIgnoreCase) ||
            stagingRoot!.StartsWith(remoteRoot + "/", StringComparison.OrdinalIgnoreCase) ||
            remoteRoot!.StartsWith(stagingRoot + "/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Set disjoint IC-ENC staging and intake directories on Scheduler.");
        if (delivery.DatasetName.Length is < 1 or > 100 || delivery.DatasetName.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not '_' and not '-'))
            throw new InvalidOperationException("The dataset name cannot be used as an IC-ENC remote path.");

        var target = $"{remoteRoot}/{delivery.DatasetName}_{delivery.Edition}_{delivery.Update:000}";
        var staging = $"{stagingRoot}/{delivery.DatasetName}_{delivery.DeliveryId:N}";
        using var archive = new ZipArchive(exchangeSet, ZipArchiveMode.Read, leaveOpen: true);
        var files = SelectFiles(archive, root);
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
            if (!await client.DirectoryExists(remoteRoot, cancellationToken) ||
                !await client.DirectoryExists(stagingRoot, cancellationToken) ||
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
