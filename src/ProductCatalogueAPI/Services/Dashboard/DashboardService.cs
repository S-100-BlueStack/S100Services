using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace ProductCatalogueAPI.Services.Dashboard;

/// <summary>Builds the operator dashboard from live evidence, package health and historical events.</summary>
public sealed class DashboardService(WorkflowDatabase database)
{
    /// <summary>Read a consistent interval, then release the database lock before filtering and projecting the response.</summary>
    internal async Task<DashboardResponse> ReadAsync(DashboardQueryOptions filter, DateTimeOffset from, DateTimeOffset to, CancellationToken token) {
        var dataset = filter.Product == "all" ? null : filter.Product;
        var (deliveries, files, events, packages) = await database.Read(token, async tx => {
            var rows = await tx.Dashboard.Read(from.ToUniversalTime(), to.ToUniversalTime(), dataset);
            return (rows.Deliveries, rows.Files, rows.Events, await tx.Packages.List());
        });
        foreach (var e in events) {
            e.Status = Enum.Parse<LifecycleStatus>(e.Status).ToString();
            e.Links = DashboardReportingProjector.CreateActivityLinks(e);
            e.Timestamp = DashboardTime.ConvertDatabaseTimeToDashboardTime(e.Timestamp.UtcDateTime);
        }
        var products = packages.SelectMany(package => package.Products.Where(x => dataset == null ||
            string.Equals(dataset, x.DatasetName, StringComparison.OrdinalIgnoreCase)).Select(x => new DashboardProduct {
                ProductId = x.ProductId,
                DatasetName = x.DatasetName,
                ProductSpecification = x.ProductSpecification,
                Held = package.Held,
                State = package.StatusOf(x)
            })).ToArray();
        var result = DashboardQueryProcessor.Execute(events, filter, DashboardReportingProjector.CreateReportAvailability(files));
        var response = DashboardQueryProcessor.CreateResponse(from, to, DashboardTime.GetDashboardNow(), result);
        DashboardReportingProjector.Apply(response, new(deliveries, products, files), filter, result.FilteredActivities, a => $"/artifacts/{a.Id}/download");
        return response;
    }
}
