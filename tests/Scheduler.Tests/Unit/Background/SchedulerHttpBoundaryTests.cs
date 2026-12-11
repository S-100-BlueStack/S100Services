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

    /// <summary>ENC reports canonical source names and matching archive evidence under its execution lease.</summary>
    [Fact]
    public async Task EncDetectionReportsTheAffectedDatasets() {
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.DetectENCChanges,
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), TimeSpan.FromMinutes(2), 1);
        var at = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        var feature = new EncFeatureChange(Guid.NewGuid().ToString("D"), "DepthArea", at, false, true, ["depthRangeMinimumValue"]);
        EncSourceChange[] changes = [new("101DK005ESBJG", at.AddMinutes(-1), [], [feature])];
        using var http = CreateClient(async message => {
            Assert.Equal(HttpMethod.Put, message.Method);
            Assert.Equal($"/catalogue/jobs/{job.JobId:D}/changes-detected", message.RequestUri!.AbsolutePath);
            var report = await message.Content!.ReadFromJsonAsync<RecordDetectedChangesRequest>();
            Assert.NotNull(report);
            Assert.Equal(job.Lease, report.Lease);
            Assert.Equal(changes[0].DatasetName, Assert.Single(report.DatasetNames));
            Assert.Equal(changes[0].Changes[0].FeatureId, Assert.Single(Assert.Single(report.EncChanges!).Changes).FeatureId);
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
