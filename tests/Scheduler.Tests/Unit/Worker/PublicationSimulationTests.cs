using System.Net;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution.Publication;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogueAPI.Options;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Checks that simulation uses the normal leased input but never invokes live FTPS.</summary>
public sealed class PublicationSimulationTests
{
    /// <summary>Downloads and verifies the reserved bytes without requiring any provider configuration.</summary>
    [Fact]
    public async Task SimulationReturnsDeliveredWithoutLiveTransport() {
        var lease = new JobLease(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.PublishDataset, lease, TimeSpan.FromMinutes(2), 1);
        var transfer = new PublicationInput(Guid.NewGuid(), "DKTEST", "S57", 2, 0, Guid.NewGuid()) { Mode = SendToIcEncMode.Simulation };
        var bytes = new byte[] { 1, 2, 3 };
        var requests = 0;
        using var http = new HttpClient(new Handler(request => {
            requests++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/input", StringComparison.Ordinal)) {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                response.Headers.Add("X-Content-SHA256", Convert.ToHexString(SHA256.HashData(bytes)));
                response.Content.Headers.ContentLength = bytes.Length;
                return response;
            }
            Assert.EndsWith("/verify", request.RequestUri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new JobLeaseStatus(TimeSpan.FromMinutes(2))) };
        })) { BaseAddress = new Uri("https://test.invalid/") };
        var options = new TestOptions();
        // If the executor accidentally calls this transport, its Live-mode guard rejects the invocation before any network access.
        var transport = new IcEncFtpsTransport(options, NullLogger<IcEncFtpsTransport>.Instance);
        var executor = new PublicationJob(new ProductCatalogueClient(http), transport, options, new TestEnvironment(), NullLogger<PublicationJob>.Instance);
        var result = await executor.RunAsync(job, new JobLeaseStatus(TimeSpan.FromMinutes(2)) { Publication = [transfer] }, default);
        Assert.NotNull(result);
        Assert.Equal(new PublicationOutcome(transfer.DeliveryId, true), Assert.Single(result.Request!.Transfers!));
        Assert.Equal(2, requests);
    }

    /// <summary>Simulated cataloguing uses the accepted plan and lease but does not require an initialized writer.</summary>
    [Theory]
    [InlineData(SendToIcEncMode.Simulation, "Development", true)]
    [InlineData(SendToIcEncMode.Simulation, "Production", false)]
    [InlineData(SendToIcEncMode.Live, "Development", false)]
    public async Task CatalogueWithoutWriterOnlySucceedsForDevelopmentSimulation(SendToIcEncMode mode, string environment, bool succeeds) {
        var lease = new JobLease(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.CatalogueDataset, lease, TimeSpan.FromMinutes(2), 1);
        var plan = new AcceptedEncPublication(Guid.NewGuid(), null, 0, 0, "101DKTEST", 2, 0,
            DateTime.UtcNow, 0, 0, 1, 0) { S101CandidateId = Guid.NewGuid(), Mode = mode };
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true)) {
            await using (var metadata = zip.CreateEntry("plan.json").Open())
                await JsonSerializer.SerializeAsync(metadata, plan);
            foreach (var name in new[] { "dataset.yaml", "index", "signature" }) {
                await using var entry = zip.CreateEntry(name).Open();
                entry.WriteByte(1);
            }
        }
        using var http = new HttpClient(new Handler(request => {
            if (request.RequestUri!.AbsolutePath.EndsWith("/input", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(buffer.ToArray()) };
            Assert.EndsWith("/verify", request.RequestUri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new JobLeaseStatus(TimeSpan.FromMinutes(2))) };
        })) { BaseAddress = new Uri("https://test.invalid/") };
        using var executor = new CatalogueDatasetJob(new ProductCatalogueClient(http), new ConfigurationBuilder().Build(),
            NullLogger<CatalogueDatasetJob>.Instance, new TestEnvironment { EnvironmentName = environment });
        if (succeeds) {
            var result = await executor.RunAsync(job, default);
            Assert.Equal(lease, result!.Request!.Lease);
        } else {
            await Assert.ThrowsAsync<InvalidOperationException>(() => executor.RunAsync(job, default));
        }
    }

    /// <summary>Mismatched or non-development simulated modes fail closed.</summary>
    [Theory]
    [InlineData(SendToIcEncMode.Simulation, SendToIcEncMode.Live, true)]
    [InlineData(SendToIcEncMode.Live, SendToIcEncMode.Simulation, true)]
    [InlineData(SendToIcEncMode.Simulation, SendToIcEncMode.Simulation, false)]
    [InlineData(SendToIcEncMode.Disabled, SendToIcEncMode.Disabled, true)]
    public void InvalidModeCannotExecute(SendToIcEncMode assigned, SendToIcEncMode configured, bool development) =>
        Assert.Throws<InvalidOperationException>(() => PublicationJob.EnsureMode(assigned, configured, development));

    private sealed class TestOptions : IOptionsMonitor<SendToIcEncOptions>
    {
        public SendToIcEncOptions CurrentValue { get; } = new() { Mode = SendToIcEncMode.Simulation };
        public SendToIcEncOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<SendToIcEncOptions, string?> listener) => null;
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
