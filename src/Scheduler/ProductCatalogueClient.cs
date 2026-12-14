using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ProductCatalogue.Contracts;

namespace ProductCatalogue.Scheduler;

/// <summary>Calls the ProductCatalogue execution protocol through the authenticated API.</summary>
/// <param name="http">Client using the Scheduler process's Windows credentials.</param>
internal sealed class ProductCatalogueClient(HttpClient http, HttpClient? transfer = null)
{
    internal async Task<ClaimedJob?> ClaimAsync(ClaimJobRequest request, CancellationToken token) {
        var started = Stopwatch.GetTimestamp();
        var job = await SendAsync<ClaimedJob>(HttpMethod.Put, "jobs/claim", request, HttpStatusCode.NoContent, token);
        return job is null ? null : job with { LeaseLifetime = job.LeaseLifetime - Stopwatch.GetElapsedTime(started) };
    }

    internal async Task<JobLeaseStatus?> CheckAsync(ClaimedJob job, bool renew, CancellationToken token, bool prepare = false) {
        var started = Stopwatch.GetTimestamp();
        // Publication preparation is a one-time handoff. A lost response stays uncertain.
        var request = new VerifyJobRequest(job.Lease, renew, prepare);
        var once = prepare && job.JobType == ScheduledJobType.PublishDataset;
        var status = await SendAsync<JobLeaseStatus>(HttpMethod.Put, $"jobs/{job.JobId:D}/verify", request, HttpStatusCode.Conflict, token, retry: !once);
        return status is null ? null : status with { LeaseLifetime = status.LeaseLifetime - Stopwatch.GetElapsedTime(started) };
    }

    /// <summary>Requests a scan tick with an ID preserved across HTTP retries.</summary>
    internal async Task EnqueueDetectionAsync(ScheduledJobType type, CancellationToken token) =>
        _ = await SendAsync<EnqueuedJob>(HttpMethod.Post, "jobs", new EnqueueRecurringJob(Guid.NewGuid(), type),
            HttpStatusCode.Conflict, token);

    /// <summary>Marks the S-101 sources of a completed ENC scan before submitting its evidence receipt.</summary>
    /// <param name="sourceNames">Canonical S-101 names observed by the archive scan.</param>
    /// <param name="token">Cancels the API request or retry delay.</param>
    internal async Task MarkEncChangesDetectedAsync(string[] sourceNames, CancellationToken token) =>
        _ = await SendAsync<object>(HttpMethod.Put, "products/changes-detected?productSpecification=S-101",
            sourceNames, HttpStatusCode.NoContent, token);

    /// <summary>Reports execution failure for the active attempt.</summary>
    internal Task<JobReceipt?> FailAsync(ClaimedJob job, JobFailureCode code, CancellationToken token) =>
        SendAsync<JobReceipt>(HttpMethod.Put, $"jobs/{job.JobId:D}/fail", new FailJobRequest(job.Lease, code), HttpStatusCode.Conflict, token);

    /// <summary>Submits the typed execution outcome and preserves the lease for receipt retries.</summary>
    /// <param name="job">Exact execution attempt.</param>
    /// <param name="result">Completed execution payload.</param>
    /// <param name="token">Cancels the HTTP request or its retry wait.</param>
    /// <returns>The committed receipt, or null when the API rejects the attempt.</returns>
    internal Task<JobReceipt?> CompleteAsync(ClaimedJob job, CompleteJobRequest result, CancellationToken token) =>
        SendAsync<JobReceipt>(HttpMethod.Put, $"jobs/{job.JobId:D}/receipt", result, HttpStatusCode.Conflict, token, transfer ?? http);

    internal async Task DownloadPublicationAsync(ClaimedJob job, Guid deliveryId, Stream destination, CancellationToken token) {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"jobs/{job.JobId:D}/input") {
            Content = JsonContent.Create(new JobInputRequest(job.Lease, deliveryId))
        };
        using var response = await (transfer ?? http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is not (> 0 and <= 256 * 1024 * 1024) ||
            !response.Headers.TryGetValues("X-Content-SHA256", out var hashes) || hashes.SingleOrDefault() is not { Length: 64 } expected)
            throw new InvalidDataException("Publication input lacks a supported size or digest.");
        await response.Content.CopyToAsync(destination, token);
        if (destination.Length != response.Content.Headers.ContentLength)
            throw new InvalidDataException("Publication input length changed during transfer.");
        destination.Position = 0;
        var hash = await SHA256.HashDataAsync(destination, token);
        if (!string.Equals(Convert.ToHexString(hash), expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Publication input hash changed during transfer.");
        destination.Position = 0;
    }

    internal async Task DownloadInputAsync(ClaimedJob job, string destination, CancellationToken token) {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"jobs/{job.JobId:D}/input") { Content = JsonContent.Create(new JobInputRequest(job.Lease)) };
        using var response = await (transfer ?? http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"ProductCatalogue input returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        if (response.Content.Headers.ContentLength is > 512L * 1024 * 1024)
            throw new InvalidDataException("The job input exceeds the transfer limit.");
        await using var output = File.Create(destination);
        await response.Content.CopyToAsync(output, token);
    }

    internal async Task<JobReceipt?> CompleteEncAsync(ClaimedJob job, bool? passed, IReadOnlyList<EncPart> parts, CancellationToken token) {
        for (var attempt = 1; ; attempt++) {
            try {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(job.Lease.InstanceId.ToString("D")), "instanceId");
                form.Add(new StringContent(job.Lease.OperationId.ToString("D")), "operationId");
                form.Add(new StringContent(job.Lease.LeaseId.ToString("D")), "leaseId");
                if (passed.HasValue)
                    form.Add(new StringContent(passed.Value.ToString(CultureInfo.InvariantCulture)), "validationPassed");
                foreach (var part in parts)
                    form.Add(new ByteArrayContent(part.Content), part.Kind, part.Name);
                using var response = await (transfer ?? http).PutAsync($"jobs/{job.JobId:D}/receipt", form, token);
                if (response.StatusCode == HttpStatusCode.Conflict)
                    return null;
                if (!response.IsSuccessStatusCode) {
                    // Do not log arbitrary response bodies; recognize only explicit protocol codes.
                    if (response.StatusCode == HttpStatusCode.BadRequest &&
                        response.Headers.TryGetValues(EncReceiptRejection.HeaderName, out var values) &&
                        values.Take(2).ToArray() is [var reason] && EncReceiptRejection.IsKnown(reason))
                        throw new EncReceiptRejectedException(reason);
                    throw new HttpRequestException($"ProductCatalogue result returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
                }
                return await response.Content.ReadFromJsonAsync<JobReceipt>(token)
                    ?? throw new InvalidDataException("ProductCatalogue returned an empty execution receipt.");
            }
            catch (Exception exception) when (attempt < 3 && !token.IsCancellationRequested && CanRetry(exception)) {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt + Random.Shared.Next(250)), token);
            }
        }
    }

    /// <summary>A protocol-defined API rejection of an ENC artifact receipt.</summary>
    /// <param name="reason">A recognized, non-sensitive rejection code.</param>
    internal sealed class EncReceiptRejectedException(string reason) : HttpRequestException("ProductCatalogue rejected the ENC artifact receipt.", null, HttpStatusCode.BadRequest)
    {
        /// <summary>Recognized rejection code supplied by the API.</summary>
        internal string Reason { get; } = reason;
    }

    internal sealed record EncPart(string Kind, string Name, byte[] Content);

    private sealed record EnqueuedJob(Guid JobId);

    private async Task<T?> SendAsync<T>(HttpMethod method, string route, object request, HttpStatusCode emptyStatus, CancellationToken token, HttpClient? requestClient = null, bool retry = true) where T : class {
        for (var attempt = 1; ; attempt++) {
            try {
                using var message = new HttpRequestMessage(method, route) { Content = JsonContent.Create(request) };
                using var response = await (requestClient ?? http).SendAsync(message, token);
                if (response.StatusCode == emptyStatus)
                    return null;
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"ProductCatalogue returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);

                return await response.Content.ReadFromJsonAsync<T>(token)
                    ?? throw new InvalidDataException("ProductCatalogue returned an empty execution response.");
            }
            catch (Exception exception) when (retry && attempt < 3 && !token.IsCancellationRequested && CanRetry(exception)) {
                // A server-side commit can precede a broken connection. The request keeps the exact claim or receipt identity.
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt + Random.Shared.Next(250)), token);
            }
        }
    }

    private static bool CanRetry(Exception exception) => exception switch {
        HttpRequestException error => error.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            || (int)error.StatusCode.Value is >= 500 and <= 599,
        OperationCanceledException or IOException => true,
        _ => false
    };
}
