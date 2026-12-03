namespace ProductCatalogue.Contracts;

/// <summary>Stable, non-sensitive reasons for rejecting an ENC artifact receipt with HTTP 400.</summary>
public static class EncReceiptRejection
{
    /// <summary>Response header carrying a recognized rejection reason.</summary>
    public const string HeaderName = "X-ProductCatalogue-Receipt-Error";
    /// <summary>The multipart receipt could not be parsed or its required fields were invalid.</summary>
    public const string InvalidForm = "InvalidForm";
    /// <summary>The submitted artifact kinds, names, sizes or cardinality were invalid.</summary>
    public const string InvalidArtifactMetadata = "InvalidArtifactMetadata";
    /// <summary>The exchange set failed structural, filename or checksum verification.</summary>
    public const string InvalidExchangeSetManifest = "InvalidExchangeSetManifest";
    /// <summary>The exchange set did not contain the reserved dataset identity and version.</summary>
    public const string InvalidExchangeSetVersion = "InvalidExchangeSetVersion";
    /// <summary>The separately supplied S-101 catalogue signature did not match the exchange set.</summary>
    public const string CatalogueSignatureMismatch = "CatalogueSignatureMismatch";

    /// <summary>Reading an uploaded artifact failed before its content could be reliably classified.</summary>
    public const string ArtifactReadError = "ArtifactReadError";

    /// <summary>Accepts only protocol-defined codes, never arbitrary remote response text.</summary>
    /// <param name="value">Response header value.</param>
    /// <returns>True when the value is a known artifact rejection.</returns>
    public static bool IsKnown(string? value) => IsPermanent(value) || value is InvalidForm or ArtifactReadError;

    /// <summary>Distinguishes content rejection from an unconfirmed read or malformed transport.</summary>
    /// <param name="value">A protocol-defined rejection reason.</param>
    /// <returns>True when repeating the same artifact automatically cannot resolve the rejection.</returns>
    public static bool IsPermanent(string? value) => value is InvalidArtifactMetadata or InvalidExchangeSetManifest or InvalidExchangeSetVersion or CatalogueSignatureMismatch;
}
