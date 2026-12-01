using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using ProductCatalogue.Contracts;

namespace ProductCatalogue.Scheduler;

/// <summary>Calls the ProductCatalogue execution protocol through the authenticated API.</summary>
/// <param name="http">Client using the Scheduler process's Windows credentials.</param>
internal sealed class ProductCatalogueClient(HttpClient http, HttpClient? transfer = null)
{
    internal async Task<ClaimedJob?> ClaimAsync(ClaimJobRequest request, CancellationToken token) {
        var started = Stopwatch.GetTimestamp();
        var job = await PostAsync<ClaimedJob>("jobs/claim", request, HttpStatusCode.NoContent, token);
        return job is null ? null : job with { LeaseLifetime = job.LeaseLifetime - Stopwatch.GetElapsedTime(started) };
    }

    internal async Task<JobLeaseStatus?> CheckAsync(ClaimedJob job, bool renew, CancellationToken token) {
        var started = Stopwatch.GetTimestamp();
        var action = renew ? "heartbeat" : "verify";
        var status = await PostAsync<JobLeaseStatus>($"jobs/{job.JobId:D}/{action}", job.Lease, HttpStatusCode.Conflict, token);
        return status is null ? null : status with { LeaseLifetime = status.LeaseLifetime - Stopwatch.GetElapsedTime(started) };
    }

    internal Task<JobReceipt?> CompleteAsync(ClaimedJob job, BathymetricScanPlan plan, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/complete", new CompleteJobRequest(job.Lease, plan), HttpStatusCode.Conflict, token);

    internal Task<JobReceipt?> FailAsync(ClaimedJob job, JobFailureCode code, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/fail", new FailJobRequest(job.Lease, code), HttpStatusCode.Conflict, token);

    internal Task<JobReceipt?> ExecuteCatalogueMaintenanceAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/catalogue-maintenance", job.Lease, HttpStatusCode.Conflict, token, transfer ?? http);

    internal Task<MailboxExecutionPlan?> PrepareMailboxAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<MailboxExecutionPlan>($"jobs/{job.JobId:D}/mailbox/plan", job.Lease, HttpStatusCode.Conflict, token);

    internal Task<bool> BeginMailboxPageAsync(ClaimedJob job, BeginMailboxPage request, CancellationToken token) =>
        WriteMailboxAsync(job, "pages", request, token);

    internal Task<bool> RecordMailboxEvidenceAsync(ClaimedJob job, RecordMailboxEvidence request, CancellationToken token) =>
        WriteMailboxAsync(job, "messages", request, token);

    internal Task<bool> CommitMailboxPageAsync(ClaimedJob job, CommitMailboxPage request, CancellationToken token) =>
        WriteMailboxAsync(job, "commit-page", request, token);

    internal Task<JobReceipt?> FinishMailboxAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/mailbox/finish", job.Lease, HttpStatusCode.Conflict, token, transfer ?? http);

    private async Task<bool> WriteMailboxAsync(ClaimedJob job, string action, object request, CancellationToken token) {
        for (var attempt = 1; ; attempt++) {
            try {
                using var response = await (transfer ?? http).PostAsJsonAsync($"jobs/{job.JobId:D}/mailbox/{action}", request, token);
                if (response.StatusCode == HttpStatusCode.Conflict)
                    return false;
                if (response.StatusCode == HttpStatusCode.NoContent)
                    return true;
                throw new HttpRequestException($"ProductCatalogue mailbox write returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
            }
            catch (Exception exception) when (attempt < 3 && !token.IsCancellationRequested && CanRetry(exception)) {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt + Random.Shared.Next(250)), token);
            }
        }
    }

    internal async Task DownloadEncInputAsync(ClaimedJob job, string destination, CancellationToken token) {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"jobs/{job.JobId:D}/enc/input") { Content = JsonContent.Create(job.Lease) };
        using var response = await (transfer ?? http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"ProductCatalogue input returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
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
                using var response = await (transfer ?? http).PostAsync($"jobs/{job.JobId:D}/enc/result", form, token);
                if (response.StatusCode == HttpStatusCode.Conflict)
                    return null;
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"ProductCatalogue result returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
                return await response.Content.ReadFromJsonAsync<JobReceipt>(token)
                    ?? throw new InvalidDataException("ProductCatalogue returned an empty execution receipt.");
            }
            catch (Exception exception) when (attempt < 3 && !token.IsCancellationRequested && CanRetry(exception)) {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt + Random.Shared.Next(250)), token);
            }
        }
    }

    internal sealed record EncPart(string Kind, string Name, byte[] Content);

    private async Task<T?> PostAsync<T>(string route, object request, HttpStatusCode emptyStatus, CancellationToken token, HttpClient? requestClient = null) where T : class {
        for (var attempt = 1; ; attempt++) {
            try {
                using var response = await (requestClient ?? http).PostAsJsonAsync(route, request, token);
                if (response.StatusCode == emptyStatus)
                    return null;
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"ProductCatalogue returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);

                return await response.Content.ReadFromJsonAsync<T>(token)
                    ?? throw new InvalidDataException("ProductCatalogue returned an empty execution response.");
            }
            catch (Exception exception) when (attempt < 3 && !token.IsCancellationRequested && CanRetry(exception)) {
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
