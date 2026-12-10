using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DataCatalague.Api.Configuration;

internal static class PackageEditContract
{
    internal const string QueryName = "contractVersion";

    internal static int? Read(IQueryCollection query) {
        if (!query.TryGetValue(QueryName, out var values)) { return 1; }
        return values.Count == 1 ? values[0] switch { "1" => 1, "2" => 2, _ => null } : null;
    }
}

/// <summary>Negotiates the editor/history representation before model binding can coerce query values.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class PackageEditContractAttribute(bool requiresEditContext = false) : Attribute, IResourceFilter, IOrderedFilter
{
    public int Order => int.MinValue;

    public void OnResourceExecuting(ResourceExecutingContext context) {
        var query = context.HttpContext.Request.Query;
        var explicitVersion = query.ContainsKey(PackageEditContract.QueryName);
        var hasEditFlag = query.TryGetValue("includeEditContext", out var editFlags);
        var editContext = hasEditFlag && editFlags.Count == 1 && bool.TryParse(editFlags[0], out var include) && include;
        if (!requiresEditContext || explicitVersion || (hasEditFlag &&
            (editFlags.Count != 1 || !bool.TryParse(editFlags[0], out _) || editContext))) {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
        }

        string? error = PackageEditContract.Read(query) is null ? "Supply contractVersion once as 1 or 2." : null;
        if (error is null && requiresEditContext && explicitVersion && !editContext) {
            error = "Supply includeEditContext=true when specifying contractVersion.";
        }
        if (error is not null) {
            context.Result = new BadRequestObjectResult(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = error });
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
