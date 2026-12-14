using System.Text.Json;
using ArcGIS.Core.Data;
using S100FC.S128.FeatureTypes;

namespace S100FC.ProductCatalogue;

/// <summary>Exact registration identity stored atomically with the S-128 ElectronicProduct edit.</summary>
/// <param name="RevisionId">Accepted candidate revision.</param>
/// <param name="DeliveryId">Accepted delivery.</param>
/// <param name="CanonicalDataset">Exact S-102 ElectronicProduct dataset name.</param>
/// <param name="BaseEdition">Expected pre-application edition.</param>
/// <param name="Edition">Accepted new edition.</param>
/// <param name="ThroughUtc">Original source cutoff.</param>
/// <param name="Mode">Stored distribution mode (1 simulation, 2 live).</param>
/// <param name="IssueDate">Verified producer issue date.</param>
/// <param name="NotForNavigation">Verified producer navigation-suitability metadata.</param>
/// <param name="ExchangeSha256">SHA-256 of exact accepted ZIP.</param>
/// <param name="ReportSha256">SHA-256 of exact verified report.</param>
public sealed record BathymetricRegistrationIdentity(Guid RevisionId, Guid DeliveryId, string CanonicalDataset, int BaseEdition,
    int Edition, DateTimeOffset ThroughUtc, int Mode, DateOnly IssueDate, bool NotForNavigation, string ExchangeSha256, string ReportSha256)
{
    /// <summary>HDF-5 format code from the supplied S-128 2.0.0 feature catalogue.</summary>
    public const int Hdf5Format = 7;

    /// <summary>Validates the required application identity before any authoritative edit.</summary>
    public bool IsValid() => RevisionId != Guid.Empty && DeliveryId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(CanonicalDataset) && BaseEdition >= 0 && Edition > BaseEdition &&
        ThroughUtc.Offset == TimeSpan.Zero && IssueDate != default && Mode is 1 or 2 &&
        IsHash(ExchangeSha256) && IsHash(ReportSha256);

    /// <summary>Tests the exact registered version and metadata; an edition match alone is insufficient.</summary>
    public bool Matches(ElectronicProduct product) => IsTarget(product) && product.editionNumber == Edition && product.updateNumber == 0 &&
        product.issueDate == IssueDate && product.updateDate is null && product.typeOfProductFormat == Hdf5Format && product.notForNavigation == NotForNavigation;

    /// <summary>Checks exact S-102 identity independently of other specifications sharing the same name.</summary>
    public bool IsTarget(ElectronicProduct product) => string.Equals(product.datasetName?.Trim(), CanonicalDataset, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(product.productSpecification?.name?.Replace("-", "", StringComparison.Ordinal), "S102", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the exact application marker; duplicate or conflicting evidence requires manual reconciliation.</summary>
    /// <param name="attachment">Existing S-128 attachment table opened on the ArcGIS lane.</param>
    /// <param name="token">Cancels the scan between rows.</param>
    /// <returns>True only for a unique matching marker.</returns>
    public bool HasMarker(Table attachment, CancellationToken token) {
        var found = false;
        // Only a GUID is interpolated. No dataset name or untrusted producer field enters the WhereClause.
        using var cursor = attachment.Search(new QueryFilter {
            WhereClause = $"ps = 'S-128.NuvionPro' AND code = 'Dataset' AND json LIKE '%{RevisionId:D}%'",
            SubFields = "json"
        }, true);
        while (cursor.MoveNext()) {
            token.ThrowIfCancellationRequested();
            using var row = cursor.Current;
            using var json = JsonDocument.Parse(Convert.ToString(row["json"])!);
            if (!json.RootElement.TryGetProperty("BathymetricRegistration", out var marker))
                continue;
            var actual = marker.Deserialize<BathymetricRegistrationIdentity>();
            if (actual?.RevisionId != RevisionId)
                continue;
            if (found || actual != this)
                throw new InvalidDataException("Conflicting S-102 registration evidence exists in S-128.");
            found = true;
        }
        return found;
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(ch => ch is >= '0' and <= '9' or >= 'A' and <= 'F');
}
