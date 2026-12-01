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
    internal async Task<ClaimedJob?> ClaimAsync(ClaimJobRequest request, CancellationToken token, bool detection = false) {
        var started = Stopwatch.GetTimestamp();
        var job = await PostAsync<ClaimedJob>(detection ? "jobs/detection/start" : "jobs/claim", request, HttpStatusCode.NoContent, token);
        return job is null ? null : job with { LeaseLifetime = job.LeaseLifetime - Stopwatch.GetElapsedTime(started) };
    }

    internal async Task<JobLeaseStatus?> CheckAsync(ClaimedJob job, bool renew, CancellationToken token) {
        var started = Stopwatch.GetTimestamp();
        var action = renew ? "heartbeat" : "verify";
        var status = await PostAsync<JobLeaseStatus>($"jobs/{job.JobId:D}/{action}", job.Lease, HttpStatusCode.Conflict, token);
        return status is null ? null : status with { LeaseLifetime = status.LeaseLifetime - Stopwatch.GetElapsedTime(started) };
    }

    internal Task<JobReceipt?> CompleteAsync(ClaimedJob job, BathymetricScanPlan plan, string[] datasetNames, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/bathymetric/result", new BathymetricScanResult(job.Lease, plan, datasetNames), HttpStatusCode.Conflict, token);

    internal Task<JobReceipt?> FailAsync(ClaimedJob job, JobFailureCode code, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/fail", new FailJobRequest(job.Lease, code), HttpStatusCode.Conflict, token);

    internal Task<JobReceipt?> ExecuteCatalogueMaintenanceAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/catalogue-maintenance", job.Lease, HttpStatusCode.Conflict, token, transfer ?? http);

    internal Task<Guid[]?> PendingCataloguePublicationsAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<Guid[]>($"jobs/{job.JobId:D}/catalogue-maintenance/pending", job.Lease, HttpStatusCode.Conflict, token);

    internal Task<AcceptedEncPublication?> PrepareCataloguePublicationAsync(ClaimedJob job, Guid packageId, CancellationToken token) =>
        PostAsync<AcceptedEncPublication>($"jobs/{job.JobId:D}/catalogue-maintenance/{packageId:D}/prepare", job.Lease, HttpStatusCode.Conflict, token, transfer ?? http);

    internal Task<JobReceipt?> CompleteCataloguePublicationAsync(ClaimedJob job, Guid packageId, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/catalogue-maintenance/{packageId:D}/complete", job.Lease, HttpStatusCode.Conflict, token);

    internal async Task<PublicationDispatch?> PreparePublicationAsync(ClaimedJob job, CancellationToken token) {
        // Lost responses are intentionally ambiguous. Reconciliation owns recovery
        // after preparation can have reserved a live transfer.
        using var response = await (transfer ?? http).PostAsJsonAsync($"jobs/{job.JobId:D}/publication/prepare", job.Lease, token);
        if (response.StatusCode == HttpStatusCode.Conflict)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PublicationDispatch>(token);
    }

    internal async Task DownloadPublicationAsync(ClaimedJob job, Guid deliveryId, Stream destination, CancellationToken token) {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"jobs/{job.JobId:D}/publication/input") {
            Content = JsonContent.Create(new PublicationDownload(job.Lease, deliveryId))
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

    internal Task<JobReceipt?> SimulatePublicationAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/publication/simulate", job.Lease, HttpStatusCode.Conflict, token, transfer ?? http);

    internal Task<JobReceipt?> CompletePublicationAsync(ClaimedJob job, PublicationResult result, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/publication/result", result, HttpStatusCode.Conflict, token);

    internal Task<JobReceipt?> FinishPairPublicationAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/publication/finish-pair", job.Lease, HttpStatusCode.Conflict, token);

    internal Task<JobReceipt?> DiscardAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/discard", job.Lease, HttpStatusCode.Conflict, token, transfer ?? http);

    internal Task<EncScanPlan?> PrepareEncScanAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<EncScanPlan>($"jobs/{job.JobId:D}/enc-source/scan-plan", job.Lease, HttpStatusCode.Conflict, token, transfer ?? http);

    internal Task<JobReceipt?> CompleteEncScanAsync(ClaimedJob job, EncScanResult result, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/enc-source/scan-result", result, HttpStatusCode.Conflict, token, transfer ?? http);

    internal Task<EncSnapshotPlan?> PrepareSnapshotAsync(ClaimedJob job, CancellationToken token) =>
        PostAsync<EncSnapshotPlan>($"jobs/{job.JobId:D}/enc-source/snapshot-plan", job.Lease, HttpStatusCode.Conflict, token);

    internal Task<JobReceipt?> CompleteSnapshotAsync(ClaimedJob job, EncSnapshotResult result, CancellationToken token) =>
        PostAsync<JobReceipt>($"jobs/{job.JobId:D}/enc-source/snapshot-result", result, HttpStatusCode.Conflict, token, transfer ?? http);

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
