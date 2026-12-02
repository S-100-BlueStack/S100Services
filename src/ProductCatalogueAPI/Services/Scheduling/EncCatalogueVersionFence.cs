using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks both independently published members against the current authoritative S-128 catalogue.</summary>
public sealed class EncCatalogueVersionFence(ScheduledJobRepository jobs, IS128Catalogue products)
{
    internal async Task<bool> IsCurrentAsync(Guid jobId, EncMemberPlan plan, CancellationToken token) {
        var pair = await jobs.ReadEncPairAsync(jobId, token);
        var source = pair.SingleOrDefault(member => member.Specification == "S101");
        var mappedMember = pair.SingleOrDefault(member => member.Specification == "S57");
        if (source is null || source.PackageId != plan.PackageId ||
            (mappedMember is not null && mappedMember.PackageId != plan.PackageId) ||
            !string.Equals(source.DatasetName, plan.SourceDatasetName, StringComparison.OrdinalIgnoreCase))
            return false;

        var (s101, s57) = await products.ReadMappedEncVersionsAsync(source.DatasetName, token);
        return Matches(s101, source) && (mappedMember is null ? s57 is null : Matches(s57, mappedMember));
    }

    private static bool Matches(ElectronicProductVersion? observed, EncMemberPlan expected) =>
        observed is not null && string.Equals(observed.DatasetName, expected.DatasetName, StringComparison.OrdinalIgnoreCase) &&
        observed.Edition == expected.PublishedEdition && (observed.Update ?? (observed.Edition == 0 ? 0 : null)) == expected.PublishedUpdate;
}
