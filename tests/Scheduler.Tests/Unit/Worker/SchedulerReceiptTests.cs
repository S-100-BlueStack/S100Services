using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler;
using ProductCatalogue.Scheduler.Execution;
using ProductCatalogue.Scheduler.Execution.ENC;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Exercises the worker's finalization path with a fake HTTP API and no native GIS work.</summary>
public sealed class SchedulerReceiptTests
{
    /// <summary>Provider outages reuse the same inputs while compiler rejection and uncertain sends stop.</summary>
    [Fact]
    public void ClassifiesInfrastructureAndSideEffects() {
        Assert.Equal(JobFailureCode.CompilerUnavailable, SchedulerWorker.ClassifyFailure(ScheduledJobType.ExportDataset, new S100CompilerPrerequisiteException()));
        Assert.Equal(JobFailureCode.ProductionFailed, SchedulerWorker.ClassifyFailure(ScheduledJobType.ExportDataset, new CompilerOutputException("test")));
        Assert.Equal(JobFailureCode.ValidatorUnavailable, SchedulerWorker.ClassifyFailure(ScheduledJobType.ValidateDataset, new InvalidOperationException()));
        Assert.Equal(JobFailureCode.TransferInterrupted, SchedulerWorker.ClassifyFailure(ScheduledJobType.ValidateDataset, new HttpRequestException()));
        Assert.Equal(JobFailureCode.TransferUncertain, SchedulerWorker.ClassifyFailure(ScheduledJobType.PublishBathymetricSurface, new TimeoutException()));
        Assert.Equal(JobFailureCode.RegistrationUnavailable, SchedulerWorker.ClassifyFailure(ScheduledJobType.ApplyAcceptedDataset, new IOException()));
    }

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
            new SchedulerSettings { ApiBaseUrl = "https://test.invalid/", PublicationEnabled = true, PollSeconds = 1 }, NullLogger<SchedulerWorker>.Instance, ReadySchedulerStartup.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        try {
            var receipt = await failure.Task.WaitAsync(timeout.Token);
            Assert.Equal(lease, receipt.Lease);
            Assert.Equal(JobFailureCode.TransferUncertain, receipt.Code);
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
            new SchedulerSettings { ApiBaseUrl = "https://test.invalid/", PublicationEnabled = true }, NullLogger<SchedulerWorker>.Instance, ReadySchedulerStartup.Instance);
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

    /// <summary>A racing heartbeat cannot cancel receipt finalization; confirmed content rejection is terminal and keeps the workspace.</summary>
    /// <param name="rejectReceipt">Whether the fake API rejects the artifact rather than committing it.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedHeartbeatDuringReceiptDoesNotCancelTransfer(bool rejectReceipt) {
        const string dataset = "101DK001";
        var jobId = Guid.NewGuid();
        var leaseId = Guid.NewGuid();
        var root = EncMemberWorkspace.GetWorkspacePath(leaseId);
        var log = new ReceiptRaceLogger();
        var claimed = false;
        var submitting = 0;
        var failureRequests = 0;
        FailJobRequest? failureReceipt = null;
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true)) {
            using var entry = zip.CreateEntry($"S100_ROOT/S-101/DATASET_FILES/{dataset}.000").Open();
            entry.WriteByte(1);
        }
        var archive = buffer.ToArray();
        using var http = CreateClient(async (message, token) => {
            var path = message.RequestUri!.AbsolutePath;
            if (path == "/jobs/claim") {
                if (claimed)
                    return new(HttpStatusCode.NoContent);
                claimed = true;
                var claim = (await message.Content!.ReadFromJsonAsync<ClaimJobRequest>(cancellationToken: token))!;
                var job = new ClaimedJob(jobId, claim.Capability, new(claim.InstanceId, Guid.NewGuid(), leaseId), TimeSpan.FromMinutes(2), 1) {
                    EncMember = new(Guid.NewGuid(), dataset, dataset, "S101", Guid.NewGuid(), 1, 0, 2, 0, "version", DateTimeOffset.UtcNow, Guid.NewGuid())
                };
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(job) };
            }
            if (path == $"/jobs/{jobId:D}/verify") {
                var verify = (await message.Content!.ReadFromJsonAsync<VerifyJobRequest>(cancellationToken: token))!;
                return verify.Renew && Volatile.Read(ref submitting) != 0
                    ? new(HttpStatusCode.Conflict)
                    : new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobLeaseStatus(TimeSpan.FromMinutes(2))) };
            }
            if (path == $"/jobs/{jobId:D}/input")
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
            if (path == $"/jobs/{jobId:D}/receipt") {
                Volatile.Write(ref submitting, 1);
                await log.RenewalRejected.Task.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                Assert.True(File.Exists(Path.Combine(root, "exchange-set.zip")));
                if (rejectReceipt) {
                    var rejection = new HttpResponseMessage(HttpStatusCode.BadRequest);
                    rejection.Headers.Add(EncReceiptRejection.HeaderName, EncReceiptRejection.InvalidArtifactMetadata);
                    return rejection;
                }
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(ScheduledJobState.Succeeded)) };
            }
            Assert.Equal($"/jobs/{jobId:D}/fail", path);
            failureReceipt = await message.Content!.ReadFromJsonAsync<FailJobRequest>(cancellationToken: token);
            Interlocked.Increment(ref failureRequests);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(rejectReceipt ? ScheduledJobState.Failed : ScheduledJobState.Pending)) };
        });
        var client = new ProductCatalogueClient(http);
        using var services = new ServiceCollection().AddSingleton(new ValidationJob(client, new SuccessfulValidator(), NullLogger<ValidationJob>.Instance)).BuildServiceProvider();
        using var worker = new SchedulerWorker(client, services,
            new SchedulerSettings { ApiBaseUrl = "https://test.invalid/", EncExecutionEnabled = true, HeartbeatSeconds = 1, PollSeconds = 1 }, log, ReadySchedulerStartup.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        try {
            await log.AttemptEnded.Task.WaitAsync(timeout.Token);
            Assert.Equal(!rejectReceipt, log.ReceiptAccepted);
            Assert.Equal(rejectReceipt ? 1 : 0, Volatile.Read(ref failureRequests));
            Assert.Equal(rejectReceipt, Directory.Exists(root));
            if (rejectReceipt)
                Assert.Equal(JobFailureCode.ResultRejected, failureReceipt!.Code);
            else
                Assert.Null(failureReceipt);
        }
        finally {
            await worker.StopAsync(CancellationToken.None);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class SuccessfulValidator : ISevenCsService
    {
        public Task<SevenCsValidationResult> ValidateDatasetAsync(string datasetName, int edition, int update, string outputPath, CancellationToken cancellationToken = default) =>
            ValidateDatasetAsync(datasetName, ProductSpecification.S101, edition, update, outputPath, cancellationToken);

        public Task<SevenCsValidationResult> ValidateDatasetAsync(string datasetName, ProductSpecification productSpecification, int edition, int update, string outputPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SevenCsValidationResult(new SummaryResponse { Critical = 0, DSNM = datasetName }, []));
    }

    private sealed class ReceiptRaceLogger : ILogger<SchedulerWorker>
    {
        internal TaskCompletionSource<bool> RenewalRejected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> AttemptEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool ReceiptAccepted { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
            var message = formatter(state, exception);
            if (logLevel == LogLevel.Debug && message.StartsWith("Job lease renewal rejected during receipt submission.", StringComparison.Ordinal))
                RenewalRejected.TrySetResult(true);
            if (message.StartsWith("Job result receipt accepted.", StringComparison.Ordinal))
                ReceiptAccepted = true;
            if (message.StartsWith("Job attempt ended.", StringComparison.Ordinal))
                AttemptEnded.TrySetResult(true);
        }
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new RecordingHandler(send)) { BaseAddress = new Uri("https://test.invalid/") };

    private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
