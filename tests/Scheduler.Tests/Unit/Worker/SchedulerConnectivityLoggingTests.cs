using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductCatalogue.Scheduler;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Checks API polling diagnostics without a live HTTP server or ArcGIS initialization.</summary>
public sealed class SchedulerConnectivityLoggingTests
{
    /// <summary>Only a refused connection should suggest starting the API; polling must recover when the API responds.</summary>
    /// <param name="connectionRefused">Whether the simulated transport failure is a refusal instead of an HTTP 503.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PollingReportsFailureAndRecovers(bool connectionRefused) {
        using var services = new ServiceCollection().BuildServiceProvider();
        var log = new ConnectivityLogger();
        using var http = new HttpClient(new UnavailableApiHandler(connectionRefused, log.Warning.Task)) { BaseAddress = new Uri("https://test.invalid/") };
        using var worker = new SchedulerWorker(new ProductCatalogueClient(http), services,
            new SchedulerSettings { ApiBaseUrl = "https://test.invalid/", PublicationEnabled = true, PollSeconds = 1 }, log, ReadySchedulerStartup.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        try {
            var warning = await log.Warning.Task.WaitAsync(timeout.Token);
            if (connectionRefused) {
                Assert.Contains("Cannot connect to ProductCatalogue API at https://test.invalid/", warning);
                Assert.Contains("Connection refused", warning);
                Assert.Contains("Verify that the API is running", warning);
                Assert.Contains("Retrying in", warning);
                Assert.Contains("PublishDataset", warning);
            }
            else {
                Assert.Contains("Scheduler request cycle failed", warning);
                Assert.Contains("HTTP 503", warning);
                Assert.DoesNotContain("Connection refused", warning);
            }
            await log.Reconnected.Task.WaitAsync(timeout.Token);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    private sealed class UnavailableApiHandler(bool connectionRefused, Task warning) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            // Fail until the worker has reported the entire retry cycle, then allow its next poll to succeed.
            if (warning.IsCompleted)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            if (connectionRefused)
                return Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError,
                    "Simulated connection failure", new SocketException((int)SocketError.ConnectionRefused)));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private sealed class ConnectivityLogger : ILogger<SchedulerWorker>
    {
        internal TaskCompletionSource<string> Warning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Reconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
            var message = formatter(state, exception);
            if (logLevel == LogLevel.Warning)
                Warning.TrySetResult(message);
            if (message.StartsWith("Scheduler API communication restored.", StringComparison.Ordinal))
                Reconnected.TrySetResult(true);
        }
    }
}
