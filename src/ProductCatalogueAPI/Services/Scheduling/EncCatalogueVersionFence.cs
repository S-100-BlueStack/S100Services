using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks both independently published members against the current authoritative S-128 catalogue.</summary>
public sealed class EncCatalogueVersionFence(ScheduledJobRepository jobs, IS128Catalogue products)
{
    internal async Task<bool> IsCurrentAsync(Guid jobId, EncMemberPlan plan, CancellationToken token) {
        var pair = await jobs.ReadEncPairAsync(jobId, token);
        if (pair is not [var first, var second])
            return false;
        var source = first.Specification == "S101" ? first : second;
        var mappedMember = first.Specification == "S57" ? first : second;
        if (source.Specification != "S101" || mappedMember.Specification != "S57" ||
            source.PackageId != plan.PackageId || mappedMember.PackageId != plan.PackageId ||
            !string.Equals(source.DatasetName, plan.SourceDatasetName, StringComparison.OrdinalIgnoreCase))
            return false;

        var (s101, s57) = await products.ReadMappedEncVersionsAsync(source.DatasetName, token);
        return Matches(s101, source) && Matches(s57, mappedMember);
    }

    private static bool Matches(ElectronicProductVersion? observed, EncMemberPlan expected) =>
        observed is not null && string.Equals(observed.DatasetName, expected.DatasetName, StringComparison.OrdinalIgnoreCase) &&
        observed.Edition == expected.PublishedEdition && observed.Update == expected.PublishedUpdate;
}
