using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Exercises the worker's finalization path with a fake HTTP API and no native GIS work.</summary>
public sealed class SchedulerReceiptTests
{
    /// <summary>Verification or executor failures must submit a failure receipt for the exact claimed attempt.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedAttemptSubmitsFailureReceipt(bool rejectVerification) {
        var failure = new TaskCompletionSource<FailJobRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = Guid.NewGuid();
        JobLease? lease = null;
        using var http = CreateClient(async (message, token) => {
            var path = message.RequestUri!.AbsolutePath;
            if (path == "/jobs/claim") {
                if (lease is not null)
                    return new(HttpStatusCode.NoContent);
                var claim = await message.Content!.ReadFromJsonAsync<ClaimJobRequest>(cancellationToken: token);
                lease = new(claim!.InstanceId, Guid.NewGuid(), Guid.NewGuid());
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ClaimedJob(jobId, claim.Capability, lease, TimeSpan.FromMinutes(2), 1)) };
            }
            if (path == $"/jobs/{jobId:D}/verify")
                return rejectVerification ? new(HttpStatusCode.Conflict) : new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobLeaseStatus(TimeSpan.FromMinutes(2))) };
            Assert.Equal($"/jobs/{jobId:D}/fail", path);
            failure.TrySetResult((await message.Content!.ReadFromJsonAsync<FailJobRequest>(cancellationToken: token))!);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(ScheduledJobState.Pending)) };
        });
        // No executor is registered, deliberately making the verified execution fail during resolution.
        using var services = new ServiceCollection().BuildServiceProvider();
        using var worker = new SchedulerWorker(new ProductCatalogueClient(http), services,
            new SchedulerSettings { ApiBaseUrl = "https://test.invalid/", PublicationEnabled = true, PollSeconds = 1 }, NullLogger<SchedulerWorker>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        try {
            var receipt = await failure.Task.WaitAsync(timeout.Token);
            Assert.Equal(lease, receipt.Lease);
            Assert.Equal(JobFailureCode.ExecutionFailed, receipt.Code);
        }
        finally { await worker.StopAsync(timeout.Token); }
    }

    /// <summary>A cancelled verification still reports failure using a separate receipt token.</summary>
    [Fact]
    public async Task ShutdownDuringVerificationSubmitsFailureReceipt() {
        var verifying = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new TaskCompletionSource<FailJobRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = Guid.NewGuid();
        JobLease? lease = null;
        using var http = CreateClient(async (message, token) => {
            var path = message.RequestUri!.AbsolutePath;
            if (path == "/jobs/claim") {
                var claim = await message.Content!.ReadFromJsonAsync<ClaimJobRequest>(cancellationToken: token);
                lease = new(claim!.InstanceId, Guid.NewGuid(), Guid.NewGuid());
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ClaimedJob(jobId, claim.Capability, lease, TimeSpan.FromMinutes(2), 1)) };
            }
            if (path == $"/jobs/{jobId:D}/verify") {
                verifying.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("Verification should be cancelled.");
            }
            Assert.Equal($"/jobs/{jobId:D}/fail", path);
            Assert.False(token.IsCancellationRequested);
            failure.TrySetResult((await message.Content!.ReadFromJsonAsync<FailJobRequest>(cancellationToken: token))!);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(ScheduledJobState.Pending)) };
        });
        using var services = new ServiceCollection().BuildServiceProvider();
        using var worker = new SchedulerWorker(new ProductCatalogueClient(http), services,
            new SchedulerSettings { ApiBaseUrl = "https://test.invalid/", PublicationEnabled = true }, NullLogger<SchedulerWorker>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        try { await verifying.Task.WaitAsync(timeout.Token); }
        finally { await worker.StopAsync(timeout.Token); }
        Assert.Equal(lease, (await failure.Task.WaitAsync(timeout.Token)).Lease);
    }

    /// <summary>Prepared results preserve their lease and use the existing completion endpoint.</summary>
    [Fact]
    public async Task PreparedResultUsesExistingReceiptEndpoint() {
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.ApplyAcceptedDataset,
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), TimeSpan.FromMinutes(2), 1);
        using var http = CreateClient(async (message, token) => {
            Assert.Equal($"/jobs/{job.JobId:D}/receipt", message.RequestUri!.AbsolutePath);
            Assert.Equal(job.Lease, (await message.Content!.ReadFromJsonAsync<CompleteJobRequest>(cancellationToken: token))!.Lease);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(ScheduledJobState.Succeeded)) };
        });
        var result = new JobExecutionResult(Request: new(job.Lease));
        Assert.Equal(ScheduledJobState.Succeeded, (await result.SubmitAsync(new ProductCatalogueClient(http), job, default))!.State);
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new RecordingHandler(send)) { BaseAddress = new Uri("https://test.invalid/") };

    private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
