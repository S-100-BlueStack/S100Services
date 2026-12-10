using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Options;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Exercises the common readiness barrier without native GIS, SQL or a distributor.</summary>
public sealed class SchedulerStartupTests
{
    /// <summary>Every enabled slot, including recurring detection, waits for the same initialization task.</summary>
    [Fact]
    public async Task AllSlotsWaitForStartupBeforeCallingApi() {
        using var services = new ServiceCollection().BuildServiceProvider();
        var startup = new ControlledStartup();
        var handler = new PollHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.invalid/") };
        using var worker = CreateWorker(http, services, AllCapabilities(), startup);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        try {
            await startup.Entered.Task.WaitAsync(timeout.Token);
            Assert.Equal(0, handler.RequestCount);

            startup.Complete();
            await handler.AllCapabilitiesClaimed.Task.WaitAsync(timeout.Token);
            Assert.Equal(5, handler.Capabilities.Count);
            Assert.True(handler.DetectionTicks > 0);
        }
        finally { await worker.StopAsync(timeout.Token); }
    }

    /// <summary>A late initialization failure cannot reserve any job or detection tick.</summary>
    [Fact]
    public async Task StartupFailureDoesNotCallApi() {
        using var services = new ServiceCollection().BuildServiceProvider();
        var startup = new ControlledStartup();
        var handler = new PollHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.invalid/") };
        using var worker = CreateWorker(http, services, AllCapabilities(), startup);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        try {
            await startup.Entered.Task.WaitAsync(timeout.Token);
            startup.Fail();
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await worker.ExecuteTask!.WaitAsync(timeout.Token));
            Assert.Equal("Simulated startup failure.", failure.Message);
            Assert.Equal(0, handler.RequestCount);
        }
        finally { await worker.StopAsync(timeout.Token); }
    }

    /// <summary>Shutdown while initialization is pending never starts a polling slot.</summary>
    [Fact]
    public async Task ShutdownDuringStartupDoesNotCallApi() {
        using var services = new ServiceCollection().BuildServiceProvider();
        var startup = new ControlledStartup();
        var handler = new PollHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.invalid/") };
        using var worker = CreateWorker(http, services, AllCapabilities(), startup);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        await startup.Entered.Task.WaitAsync(timeout.Token);
        await worker.StopAsync(timeout.Token);
        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal(0, handler.RequestCount);
    }

    /// <summary>A missing or invalid writer configuration cannot fall back to a configured reader or allow any polling.</summary>
    /// <param name="publicationPath">Effective writer path, including an empty environment-specific override.</param>
    /// <param name="reason">Expected configuration failure classification.</param>
    [Theory]
    [InlineData(null, "missing or empty")]
    [InlineData("", "missing or empty")]
    [InlineData("relative.sde", "fully qualified")]
    public async Task InvalidPublicationConnectionPreventsAnyClaim(string? publicationPath, string reason) {
        // No ArcGIS, compiler or distributor services are registered. The real startup must fail on the connection key first.
        using var services = new ServiceCollection().BuildServiceProvider();
        var settings = AllCapabilities();
        var configuration = new ConfigurationManager();
        configuration["Connections:S128Connection"] = Path.GetFullPath("source.sde");
        if (publicationPath is not null)
            configuration["Connections:S128PublicationConnection"] = publicationPath;
        var startup = new SchedulerStartup(services, configuration, settings, new TestEnvironment(), NullLogger<SchedulerStartup>.Instance);
        var handler = new PollHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.invalid/") };
        using var worker = CreateWorker(http, services, settings, startup);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try {
            await worker.StartAsync(timeout.Token);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await worker.ExecuteTask!.WaitAsync(timeout.Token));
            Assert.Contains("Connections:S128PublicationConnection", failure.Message);
            Assert.Contains(reason, failure.Message);
            Assert.Equal(0, handler.RequestCount);
        }
        finally { await worker.StopAsync(timeout.Token); }
    }

    /// <summary>Simulation requires neither FTPS credentials nor remote directories.</summary>
    [Fact]
    public void SimulationDoesNotRequireLiveTransportConfiguration() =>
        SchedulerStartup.ValidatePublicationConfiguration(new SendToIcEncOptions { Mode = SendToIcEncMode.Simulation }, development: true);

    /// <summary>Disabled, non-development simulation and incompletely configured live transfer cannot start a publication slot.</summary>
    /// <param name="mode">Locally selected publication mode.</param>
    /// <param name="development">Whether the host permits simulation.</param>
    [Theory]
    [InlineData(SendToIcEncMode.Disabled, true)]
    [InlineData(SendToIcEncMode.Simulation, false)]
    [InlineData(SendToIcEncMode.Live, true)]
    public void InvalidPublicationConfigurationFailsBeforePolling(SendToIcEncMode mode, bool development) =>
        Assert.Throws<InvalidOperationException>(() => SchedulerStartup.ValidatePublicationConfiguration(new SendToIcEncOptions { Mode = mode }, development));

    /// <summary>Both live intake directories must be disjoint from staging, not merely the one selected by the first job.</summary>
    [Fact]
    public void LivePublicationChecksBothIntakeDirectories() {
        var options = new SendToIcEncOptions {
            Mode = SendToIcEncMode.Live, Host = "test.invalid", Username = "test", Password = "test-only",
            S57RemoteRoot = "/intake57", S101RemoteRoot = "/staging/intake101", StagingRoot = "/staging"
        };
        Assert.Throws<InvalidOperationException>(() => SchedulerStartup.ValidatePublicationConfiguration(options, development: false));
        options.S101RemoteRoot = "/intake101";
        SchedulerStartup.ValidatePublicationConfiguration(options, development: false);
    }

    /// <summary>Disabled capabilities do not require any connection, provider, or compiler configuration.</summary>
    [Fact]
    public async Task DisabledCapabilitiesNeedNoPrerequisites() {
        using var services = new ServiceCollection().BuildServiceProvider();
        var startup = new SchedulerStartup(services, new ConfigurationManager(), new SchedulerSettings(), new TestEnvironment(), NullLogger<SchedulerStartup>.Instance);
        await startup.InitializeAsync(CancellationToken.None);
    }

    private static SchedulerSettings AllCapabilities() => new() {
        ApiBaseUrl = "https://test.invalid/", EncSourceEnabled = true, EncDetectionEnabled = true,
        EncExecutionEnabled = true, PublicationEnabled = true, CataloguePublicationEnabled = true, PollSeconds = 1
    };

    private static SchedulerWorker CreateWorker(HttpClient http, IServiceProvider services, SchedulerSettings settings, ISchedulerStartup startup) =>
        new(new ProductCatalogueClient(http), services, settings, NullLogger<SchedulerWorker>.Instance, startup);

    private sealed class ControlledStartup : ISchedulerStartup
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task InitializeAsync(CancellationToken stoppingToken) {
            Entered.TrySetResult();
            return _completion.Task.WaitAsync(stoppingToken);
        }
        internal void Complete() => _completion.TrySetResult();
        internal void Fail() => _completion.TrySetException(new InvalidOperationException("Simulated startup failure."));
    }

    private sealed class PollHandler : HttpMessageHandler
    {
        private int _requests;
        private int _detectionTicks;
        internal int RequestCount => Volatile.Read(ref _requests);
        internal int DetectionTicks => Volatile.Read(ref _detectionTicks);
        internal ConcurrentDictionary<ScheduledJobType, byte> Capabilities { get; } = new();
        internal TaskCompletionSource AllCapabilitiesClaimed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Interlocked.Increment(ref _requests);
            if (request.RequestUri!.AbsolutePath == "/jobs") {
                Interlocked.Increment(ref _detectionTicks);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { JobId = Guid.NewGuid() }) };
            }
            Assert.Equal("/jobs/claim", request.RequestUri.AbsolutePath);
            var claim = await request.Content!.ReadFromJsonAsync<ClaimJobRequest>(cancellationToken: cancellationToken);
            Capabilities.TryAdd(claim!.Capability, 0);
            if (Capabilities.Count == 5)
                AllCapabilitiesClaimed.TrySetResult();
            return new(HttpStatusCode.NoContent);
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>Explicitly bypasses startup in tests that isolate job execution and receipt behavior.</summary>
internal sealed class ReadySchedulerStartup : ISchedulerStartup
{
    internal static ReadySchedulerStartup Instance { get; } = new();

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken stoppingToken) {
        stoppingToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
