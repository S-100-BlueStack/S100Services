using Serilog.Events;

namespace ProductCatalogueAPI.Hosting;

/// <summary>Preserves actionable request diagnostics while demoting routine Scheduler traffic.</summary>
internal static class RequestLoggingPolicy
{
    /// <summary>Request-local marker set only by the lease renewal branch, not by normal job verification.</summary>
    internal static readonly object Heartbeat = new();

    /// <summary>Chooses the completion log level without inspecting request bodies or exposing lease credentials.</summary>
    /// <param name="context">Completed HTTP request and its response status.</param>
    /// <param name="elapsed">Request duration in milliseconds.</param>
    /// <param name="exception">Unhandled request exception, if present.</param>
    /// <returns>Debug for routine successful polling and renewals; errors and unusually slow requests remain visible.</returns>
    internal static LogEventLevel GetLevel(HttpContext context, double elapsed, Exception? exception) {
        var status = context.Response.StatusCode;
        if (exception is not null || status >= 500)
            return LogEventLevel.Error;
        if (status >= 400)
            return LogEventLevel.Warning;
        if (elapsed < 1000 && HttpMethods.IsPut(context.Request.Method) &&
            (status == StatusCodes.Status204NoContent && string.Equals(context.Request.Path.Value?.TrimEnd('/'), "/jobs/claim", StringComparison.OrdinalIgnoreCase) ||
             status == StatusCodes.Status200OK && context.Items.ContainsKey(Heartbeat)))
            return LogEventLevel.Debug;
        return LogEventLevel.Information;
    }
}
