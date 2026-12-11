using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DataCatalague.Api.Configuration;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PackageMetadataBatchBodyLimitAttribute : Attribute, IAsyncResourceFilter
{
    // An escaped identifier can use six JSON bytes per UTF-16 code unit.
    internal const int MaximumBytes = 256 * 1024;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next) {
        if (context.HttpContext.Request.ContentLength > MaximumBytes) {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
            return;
        }

        var executed = await next();
        // Keep the host's 413 for a streamed body that exceeds RequestSizeLimit during JSON binding.
        if (executed.Exception is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge }
            && !context.HttpContext.Response.HasStarted) {
            // The inner pipeline has unwound, so write the status directly on the response.
            context.HttpContext.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            executed.ExceptionHandled = true;
        }
    }
}
