using System.Net;
using System.Net.Http.Json;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Checks the Scheduler's standalone HTTP protocol without starting an API project.</summary>
public sealed class SchedulerHttpBoundaryTests
{
    /// <summary>A detection tick calls the common queue and retains the execution identity.</summary>
    [Fact]
    public async Task DetectionUsesTheCommonClaimEndpoint() {
        const ScheduledJobType type = ScheduledJobType.DetectENCChanges;
        var request = new ClaimJobRequest(Guid.NewGuid(), Guid.NewGuid(), type);
        var job = new ClaimedJob(Guid.NewGuid(), type, new(request.InstanceId, Guid.NewGuid(), Guid.NewGuid()),
            TimeSpan.FromMinutes(2), 1);
        using var http = CreateClient(async message => {
            Assert.Equal(HttpMethod.Put, message.Method);
            Assert.Equal("/catalogue/jobs/claim", message.RequestUri!.AbsolutePath);
            Assert.Equal(request, await message.Content!.ReadFromJsonAsync<ClaimJobRequest>());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(job) };
        });
        var result = await new ProductCatalogueClient(http).ClaimAsync(request, default);
        Assert.Equal(job.JobId, result?.JobId);
        Assert.Equal(job.Lease, result?.Lease);
    }

    /// <summary>The catalogue writer sends the exact lease when confirming authoritative application.</summary>
    [Fact]
    public async Task PublicationConfirmsTheExactPackageAndLease() {
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.ApplyAcceptedDataset,
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), TimeSpan.FromMinutes(2), 1);
        using var http = CreateClient(async message => {
            Assert.Equal($"/catalogue/jobs/{job.JobId:D}/receipt", message.RequestUri!.AbsolutePath);
            Assert.Equal(HttpMethod.Put, message.Method);
            Assert.Equal(job.Lease, (await message.Content!.ReadFromJsonAsync<CompleteJobRequest>())?.Lease);
            return new(HttpStatusCode.Conflict);
        });
        Assert.Null(await new ProductCatalogueClient(http).CompleteAsync(job, new(job.Lease), default));
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new RecordingHandler(send)) { BaseAddress = new Uri("https://productcatalogue.invalid/catalogue/") };

    private sealed class RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
