using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Production;
using ProductCatalogueAPI.Services.Dashboard;
using static ProductCatalogueAPI.Contracts.ResponseTypes;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Read-only Copenhagen reporting over package history and exact live decisions.</summary>
[ApiController, Route("dashboard"), Authorize("productmanager:access")]
public sealed class DashboardController(PackageStore store) : ControllerBase
{
    /// <summary>Apply date, product, event, report, paging and sort filters before returning dashboard metrics.</summary>
    [HttpGet]
    public async Task<ActionResult<DashboardResponse>> Get(string? from, string? to, string? search, string? product, string? type, string? status,
        string? importance, string? reports, int? pageSize, string? cursor, string? sortBy, string? sortDirection, CancellationToken token) {
        if (!DashboardTime.TryCreateDashboardRange(from, to, out var start, out var end, out _, out _, out var error) ||
            !DashboardQueryOptions.TryCreate(search, product, type, status, importance, reports, pageSize, cursor, out var options, out error, sortBy ?? (Request.Query.ContainsKey("sortBy") ? "" : null), sortDirection ?? (Request.Query.ContainsKey("sortDirection") ? "" : null)))
            return BadRequest(error);
        return Ok(await store.Run(token, s => DashboardReport.Read(s, options, start, end), true));
    }
}