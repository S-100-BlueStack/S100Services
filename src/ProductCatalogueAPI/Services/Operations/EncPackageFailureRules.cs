using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Operations;

/// <summary>Failure retirement rules shared by action discovery and the transaction's final eligibility check.</summary>
public static class EncPackageFailureRules
{
    /// <summary>History marker for an acknowledged rejected candidate and its retired edition.</summary>
    public const string HistoryCode = "ENC_PACKAGE_ACKNOWLEDGED";

    /// <summary>History marker storing the immutable source boundary only when the entire package is retired.</summary>
    public const string ReplayCutoffCode = "ENC_REPLAY_RETIRED";

    /// <summary>Whether a rejected candidate can be retired without interrupting active builds.</summary>
    /// <param name="package">Exact current shared snapshot.</param>
    /// <param name="s101">Current source track.</param>
    /// <param name="s57">Current mapped S-57 track.</param>
    /// <returns>True when the pair contains a current rejection and neither member has work that prevents acknowledgement.</returns>
    public static bool CanAcknowledge(EncPackage package, ProductExportTrackRecord? s101, ProductExportTrackRecord? s57) =>
        !package.IsPaused && s101 is not null &&
        s101.ProductSpecification == ProductSpecification.S101 &&
        string.Equals(s101.DatasetName, package.SourceDatasetName, StringComparison.OrdinalIgnoreCase) &&
        (package.S57DatasetName is null ? s57 is null :
            s57 is { ProductSpecification: ProductSpecification.S57 } &&
            string.Equals(s57.DatasetName, package.S57DatasetName, StringComparison.OrdinalIgnoreCase) && IsRetirable(s57)) &&
        IsRetirable(s101) && (s101.State == ProductState.Rejected || s57?.State == ProductState.Rejected);

    /// <summary>Creates a receipt bound to one exact rejected delivery, including across replacement attempts.</summary>
    /// <param name="packageId">Shared snapshot that owns the rejected delivery.</param>
    /// <param name="sourceName">Canonical S-101 name of the package.</param>
    /// <param name="deliveryId">Exact rejected provider delivery.</param>
    /// <returns>Stable reference stored with the retired candidate event.</returns>
    public static string Receipt(Guid packageId, string sourceName, Guid deliveryId) => $"ENC rejection acknowledgement {packageId:D}/{sourceName}/{deliveryId:D}";

    /// <summary>Acknowledgement must wait for active builds and manual Holds to clear.</summary>
    private static bool IsRetirable(ProductExportTrackRecord track) => !track.IsManuallyFrozen && !track.HasActiveWork &&
        (track.State is ProductState.Idle or ProductState.Exported or ProductState.ReadyForDistribution or
            ProductState.InTransit or ProductState.AcceptedForDistribution or ProductState.Rejected or ProductState.Error ||
         track.State == ProductState.ChangesDetected && track.CandidateEdition is null && track.AcknowledgedEdition.HasValue);
}
