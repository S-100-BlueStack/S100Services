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

    /// <summary>ENC submits the detected S-101 names to the product endpoint as a JSON array.</summary>
    [Fact]
    public async Task EncDetectionMarksSourceNamesBySpecification() {
        string[] names = ["101DK005ESBJG"];
        using var http = CreateClient(async message => {
            Assert.Equal(HttpMethod.Put, message.Method);
            Assert.Equal("/catalogue/products/changes-detected?productSpecification=S-101", message.RequestUri!.PathAndQuery);
            Assert.Equal(names, await message.Content!.ReadFromJsonAsync<string[]>());
            return new(HttpStatusCode.NoContent);
        });

        await new ProductCatalogueClient(http).MarkEncChangesDetectedAsync(names, default);
    }

    /// <summary>ENC sends its archive evidence through the common job receipt.</summary>
    [Fact]
    public async Task EncDetectionReportsTheAffectedDatasets() {
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.DetectENCChanges,
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), TimeSpan.FromMinutes(2), 1);
        var at = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        var feature = new EncFeatureChange(Guid.NewGuid().ToString("D"), "DepthArea", at, false, true, ["depthRangeMinimumValue"]);
        EncSourceChange[] changes = [new("101DK005ESBJG", at.AddMinutes(-1), [], [feature])];
        using var http = CreateClient(async message => {
            Assert.Equal(HttpMethod.Put, message.Method);
            Assert.Equal($"/catalogue/jobs/{job.JobId:D}/receipt", message.RequestUri!.AbsolutePath);
            var report = await message.Content!.ReadFromJsonAsync<CompleteJobRequest>();
            Assert.NotNull(report);
            Assert.Equal(job.Lease, report.Lease);
            var source = Assert.Single(report.Changes!);
            Assert.Equal(changes[0].DatasetName, source.DatasetName);
            Assert.Equal(feature.FeatureId, Assert.Single(source.Changes).FeatureId);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(ScheduledJobState.Succeeded)) };
        });
        Assert.Equal(ScheduledJobState.Succeeded, (await new ProductCatalogueClient(http).CompleteAsync(job, new(job.Lease, Changes: changes), default))?.State);
    }

    /// <summary>Bathymetric detection continues to submit its current receipt payload.</summary>
    [Fact]
    public async Task BathymetricDetectionContinuesUsingTheReceiptEndpoint() {
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.DetectBathymetricSurfaceChanges,
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), TimeSpan.FromMinutes(2), 1);
        using var http = CreateClient(async message => {
            Assert.Equal($"/catalogue/jobs/{job.JobId:D}/receipt", message.RequestUri!.AbsolutePath);
            var report = await message.Content!.ReadFromJsonAsync<CompleteJobRequest>();
            Assert.NotNull(report);
            Assert.Equal(job.Lease, report.Lease);
            Assert.Equal("102DK00TEST", Assert.Single(report.BathymetricChanges!));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(ScheduledJobState.Succeeded)) };
        });
        Assert.Equal(ScheduledJobState.Succeeded,
            (await new ProductCatalogueClient(http).CompleteAsync(job, new(job.Lease, BathymetricChanges: ["102DK00TEST"]), default))?.State);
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
