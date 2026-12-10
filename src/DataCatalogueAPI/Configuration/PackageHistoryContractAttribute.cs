using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DataCatalague.Api.Configuration;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PackageHistoryContractAttribute : Attribute, IResourceFilter, IOrderedFilter
{
    public int Order => int.MinValue;

    internal static int? Read(IQueryCollection query) {
        if (query.TryGetValue(PackageEditContract.QueryName, out var values) &&
            values.Count == 1) {
            if (values[0] == "5") { return 5; }
            if (values[0] == "4") { return 4; }
            if (values[0] == "3") { return 3; }
        }
        return PackageEditContract.Read(query);
    }

    public void OnResourceExecuting(ResourceExecutingContext context) {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        if (Read(context.HttpContext.Request.Query) is null) {
            context.Result = new BadRequestObjectResult(new ProblemDetails {
                Status = StatusCodes.Status400BadRequest, Title = "Supply contractVersion once as 1, 2, 3, 4 or 5.",
            });
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
