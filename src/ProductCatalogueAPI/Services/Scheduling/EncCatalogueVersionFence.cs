using ProductCatalogue.Contracts;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Checks both independently published members against the current authoritative S-128 catalogue.</summary>
public sealed class EncCatalogueVersionFence(ScheduledJobRepository jobs, IProductManager products)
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

        var catalogue = products.ElectronicProductManager;
        var mapped = catalogue.GetMappedElectronicProducts(source.DatasetName, "S57");
        if (mapped.Count != 1 || !string.Equals(mapped[0].datasetName?.Trim(), mappedMember.DatasetName, StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (var member in pair) {
            var version = await catalogue.ReadElectronicProductVersionAsync(member.DatasetName, member.Specification, token);
            if (version is null || !string.Equals(version.DatasetName, member.DatasetName, StringComparison.OrdinalIgnoreCase) ||
                version.Edition != member.PublishedEdition || version.Update != member.PublishedUpdate)
                return false;
        }
        return true;
    }
}
