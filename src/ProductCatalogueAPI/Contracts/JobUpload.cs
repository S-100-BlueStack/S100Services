using System.Security.Cryptography;

namespace ProductCatalogueAPI.Contracts;

/// <summary>One bounded multipart result, ordered and hashed before the service opens a transaction.</summary>
internal sealed record JobUpload(string Kind, string FileName, byte[] Content, string Sha256)
{
    internal static bool SafeName(string? name) => name is { Length: > 0 and <= 200 } && name is not ("." or "..") &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>Bound and digest each file in a stable order before acquiring a write lock.</summary>
    internal static async Task<List<JobUpload>> ReadFiles(IFormFileCollection files, CancellationToken token) {
        if (files.Count > 10 || files.Sum(x => x.Length) > 512L * 1024 * 1024 || files.Any(f => !SafeName(f.FileName) || f.Length <= 0 ||
            f.Length > 256L * 1024 * 1024 || f.Name == "validationReport" && f.Length > 32 * 1024 * 1024) ||
            files.Select(x => x.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
            throw new InvalidDataException();
        var outputs = new List<JobUpload>();
        foreach (var f in files.OrderBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.FileName, StringComparer.Ordinal)) {
            var bytes = new byte[checked((int)f.Length)];
            await using var stream = f.OpenReadStream();
            await stream.ReadExactlyAsync(bytes, token);
            outputs.Add(new(f.Name, f.FileName, bytes, Convert.ToHexString(SHA256.HashData(bytes))));
        }
        return outputs;
    }
}
