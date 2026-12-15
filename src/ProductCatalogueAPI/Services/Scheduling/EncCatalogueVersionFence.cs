using System.Diagnostics;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks independently published members against a bounded-age observation of the authoritative S-128 catalogue.</summary>
public sealed class EncCatalogueVersionFence(ScheduledJobRepository jobs, IS128Catalogue products)
{
    /// <summary>Prevents new claims while the catalogue is unavailable without taking a native read.</summary>
    internal bool IsAvailable => products.IsAvailable;

    /// <summary>Checks the SQL reservation against one catalogue observation, with a live read at distributor reservation and irreversible handoff.</summary>
    internal async Task<bool> IsCurrentAsync(Guid jobId, EncMemberPlan plan, CancellationToken token, bool refreshCatalogue = false) {
        var started = Stopwatch.GetTimestamp();
        var pair = await jobs.ReadEncPairAsync(jobId, token);
        var sqlElapsed = Stopwatch.GetElapsedTime(started);
        var source = pair.SingleOrDefault(member => member.Specification == "S101");
        var mappedMember = pair.SingleOrDefault(member => member.Specification == "S57");
        if (source is null || source.PackageId != plan.PackageId ||
            (mappedMember is not null && mappedMember.PackageId != plan.PackageId) ||
            !string.Equals(source.DatasetName, plan.SourceDatasetName, StringComparison.OrdinalIgnoreCase))
            return false;

        var catalogueStarted = Stopwatch.GetTimestamp();
        try {
            var (s101, s57) = refreshCatalogue ? await products.ReadFreshMappedEncVersionsAsync(source.DatasetName, token)
                : await products.ReadMappedEncVersionsAsync(source.DatasetName, token);
            return Matches(s101, source) && (mappedMember is null ? s57 is null : Matches(s57, mappedMember));
        }
        finally {
            Serilog.Log.ForContext<EncCatalogueVersionFence>().Information("ENC catalogue version check ended. JobId: {JobId}. DatasetName: {DatasetName}. SqlMs: {SqlMs:F1}. CatalogueMs: {CatalogueMs:F1}. FreshRead: {FreshRead}. RequestCancelled: {RequestCancelled}.", jobId, source.DatasetName, sqlElapsed.TotalMilliseconds, Stopwatch.GetElapsedTime(catalogueStarted).TotalMilliseconds, refreshCatalogue, token.IsCancellationRequested);
        }
    }

    /// <summary>Checks both bases even when only one member still needs delivery. The worker repeats the live fence.</summary>
    internal async Task<bool> CanPublishAsync(EncPackage package, ProductExportTrackRecord? primary, ProductExportTrackRecord? mapped, CancellationToken token) {
        if (!IsAvailable || primary is null) return false;
        var (source, peer) = await products.ReadMappedEncVersionsAsync(package.SourceDatasetName, token);
        static bool Current(ElectronicProductVersion? version, ProductExportTrackRecord track) =>
            version is not null && string.Equals(version.DatasetName, track.DatasetName, StringComparison.OrdinalIgnoreCase) &&
            version.Edition == track.PublishedEdition && (version.Update ?? (version.Edition == 0 ? 0 : null)) == track.PublishedUpdate;
        return Current(source, primary) && (mapped is null ? peer is null : Current(peer, mapped));
    }

    /// <summary>Checks the full mapping before offering or admitting exceptional validation recovery.</summary>
    internal async Task<Guid?> RecoverValidationAsync(string source, Guid packageId, bool enqueue, CancellationToken token, string? snapshot = null) {
        if (!IsAvailable) return null;
        var (primary, mapped) = enqueue ? await products.ReadFreshMappedEncVersionsAsync(source, token)
            : await products.ReadMappedEncVersionsAsync(source, token);
        if (primary is null || !source.Equals(primary.DatasetName, StringComparison.OrdinalIgnoreCase)) return null;
        return await jobs.RecoverValidationAsync(packageId, primary, mapped, enqueue, token, snapshot);
    }

    private static bool Matches(ElectronicProductVersion? observed, EncMemberPlan expected) =>
        observed is not null && string.Equals(observed.DatasetName, expected.DatasetName, StringComparison.OrdinalIgnoreCase) &&
        observed.Edition == expected.PublishedEdition && (observed.Update ?? (observed.Edition == 0 ? 0 : null)) == expected.PublishedUpdate;
}
