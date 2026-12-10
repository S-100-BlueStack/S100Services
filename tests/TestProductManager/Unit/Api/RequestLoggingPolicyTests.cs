using Microsoft.AspNetCore.Http;
using ProductCatalogueAPI.Hosting;
using Serilog.Events;

namespace TestProductCatalogueAPI.Unit.Api;

/// <summary>Routine polling must not obscure job failures or meaningful execution requests.</summary>
public sealed class RequestLoggingPolicyTests
{
    /// <summary>Verifies routine traffic is demoted without suppressing errors or slow requests.</summary>
    [Theory]
    [InlineData("PUT", "/jobs/claim", 204, false, 5, LogEventLevel.Debug)]
    [InlineData("PUT", "/jobs/claim", 200, false, 5, LogEventLevel.Information)]
    [InlineData("PUT", "/jobs/claim", 204, false, 1200, LogEventLevel.Information)]
    [InlineData("PUT", "/jobs/claim", 503, false, 5, LogEventLevel.Error)]
    [InlineData("PUT", "/jobs/id/verify", 200, true, 5, LogEventLevel.Debug)]
    [InlineData("PUT", "/jobs/id/verify", 409, true, 5, LogEventLevel.Warning)]
    [InlineData("PUT", "/jobs/id/verify", 200, false, 5, LogEventLevel.Information)]
    [InlineData("GET", "/products", 200, false, 5, LogEventLevel.Information)]
    public void ExpectedRequestLevel(string method, string path, int status, bool heartbeat, double elapsed, LogEventLevel expected) {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.StatusCode = status;
        if (heartbeat)
            context.Items[RequestLoggingPolicy.Heartbeat] = true;
        Assert.Equal(expected, RequestLoggingPolicy.GetLevel(context, elapsed, null));
    }
}
