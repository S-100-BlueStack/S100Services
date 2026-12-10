namespace DataCatalague.Api.Services;

/// <summary>Derives and projects source labels without exposing private URI components.</summary>
internal static class PackageSourceReference
{
    internal static string GetReferenceFileName(Uri uri) {
        var path = PublicPath(uri);
        // A direct database reference has its attachment ID in the authority.
        return uri.Scheme == "database" && path is ("" or "/")
            ? uri.Host : Path.GetFileName(path);
    }

    internal static string FileNameForResponse(string fileName, Uri? uri) {
        // Older reference-based creation took the basename of the entire URI string.
        // Match that derivation before replacing it, so stored archive names remain intact.
        return uri is not null && (PrivateSuffixStart(uri) >= 0 || uri.UserInfo.Length > 0) &&
            string.Equals(fileName, Path.GetFileName(uri.OriginalString), StringComparison.Ordinal)
                ? GetReferenceFileName(uri) : fileName;
    }

    internal static string? ForResponse(Uri? uri) =>
        uri?.Scheme == "database"
            ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : uri is null ? null : PublicPath(uri);

    private static string PublicPath(Uri uri) {
        var suffix = PrivateSuffixStart(uri);
        if (suffix < 0) { return uri.AbsolutePath; }

        // Some schemes treat a literal query marker as part of AbsolutePath.
        return Uri.TryCreate(uri.OriginalString[..suffix], UriKind.Absolute, out var pathUri)
            ? pathUri.AbsolutePath : string.Empty;
    }

    private static int PrivateSuffixStart(Uri uri) {
        var original = uri.OriginalString.AsSpan();
        // Implicit local paths can contain a literal '#' in the filename.
        if (uri.IsFile && !original.TrimStart().StartsWith("file:", StringComparison.OrdinalIgnoreCase)) { return -1; }
        return original.IndexOfAny('?', '#');
    }
}
