using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Persists lease-owned mailbox evidence and the corresponding poll checkpoint.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/mailbox")]
public sealed class MailboxExecutionController(ScheduledJobRepository jobs, ValidationEmailService inbox,
    IOptions<ValidationEmailOptions> emailOptions, IOptions<ScheduledJobOptions> schedulerOptions, IValidationEmailParser parser) : ControllerBase
{
    private ValidationEmailOptions Settings => emailOptions.Value;
    private bool Enabled => schedulerOptions.Value.MailboxExecutionEnabled && Settings.Mode != ValidationEmailMode.Disabled;
    private string WorkerSid => User.FindFirstValue(ClaimTypes.PrimarySid)!;

    /// <summary>Gets the authoritative mailbox cursor or a durable retry-only plan.</summary>
    [HttpPost("plan")]
    public async Task<ActionResult<MailboxExecutionPlan>> Plan(Guid id, JobLease lease, CancellationToken token) {
        if (!Enabled || !IsLease(lease))
            return Conflict();

        var plan = await jobs.PrepareMailboxAsync(id, lease, WorkerSid, Settings, token);
        return plan is null ? Conflict() : Ok(plan);
    }

    /// <summary>Records the full set of expected transport identities before cursor advancement is possible.</summary>
    [HttpPost("pages")]
    [RequestSizeLimit(512 * 1024)]
    public async Task<IActionResult> BeginPage(Guid id, BeginMailboxPage request, CancellationToken token) {
        if (!Enabled || !IsLease(request.Lease))
            return Conflict();

        if (request.PageId == Guid.Empty || request.MessageIds is null || request.MessageIds.Length > 256 ||
            request.MessageIds.Any(messageId => !IsTransportId(messageId)) ||
            request.MessageIds.Distinct(StringComparer.Ordinal).Count() != request.MessageIds.Length ||
            request.ExpectedCursor is not null && !Settings.IsDeltaCursor(request.ExpectedCursor) ||
            (request.Reset ? request.ExpectedCursor is null || request.NextCursor is not null || !request.Complete || request.MessageIds.Length != 0
                : request.NextCursor is null || !Settings.IsDeltaCursor(request.NextCursor)))
            return BadRequest("Invalid mailbox page declaration.");

        return await jobs.BeginMailboxPageAsync(id, request, WorkerSid, Settings.ExecutionStamp(), token) ? NoContent() : Conflict();
    }

    /// <summary>Captures a single declared message or accounts for correspondence outside the relevant subject scope.</summary>
    [HttpPost("messages")]
    [RequestSizeLimit(24 * 1024 * 1024)]
    public async Task<IActionResult> RecordEvidence(Guid id, RecordMailboxEvidence request, CancellationToken token) {
        if (!Enabled || !IsLease(request.Lease))
            return Conflict();
        var evidence = request.Message;
        if (request.PageId == Guid.Empty || evidence is null || !IsTransportId(evidence.Id) ||
            evidence.InternetMessageId is { Length: > 2048 } || evidence.Sender is null or { Length: > 320 } ||
            evidence.Subject is null or { Length: > 2048 } || evidence.Body is null or { Length: > 262144 } ||
            evidence.RetrievalProblem is { Length: > 64 } || evidence.Attachments is null or { Length: > 16 } ||
            evidence.Attachments.Any(part => part is null || part.Name is null or { Length: > 260 } ||
                part.Content is null || part.Content.Length > ValidationEmailLimits.MaxAttachmentBytes) ||
            evidence.Attachments.Sum(part => (long)part.Content.Length) > 16 * 1024 * 1024)
            return BadRequest("Invalid or oversized mailbox message evidence.");

        var retain = evidence.RetrievalProblem is not null || parser.IsRelevantSubject(evidence.Subject);
        var message = new ValidationEmailMessage(evidence.Id, evidence.InternetMessageId, evidence.Sender, evidence.ReceivedAt,
            evidence.Subject, evidence.Body, evidence.Attachments.Select(part => new ValidationEmailAttachment(part.Name, part.Content)).ToArray(),
            evidence.TrustedSender, evidence.RetrievalProblem);
        return await jobs.RecordMailboxEvidenceAsync(id, request.Lease, request.PageId, message, retain, WorkerSid, Settings.ExecutionStamp(), token)
            ? NoContent() : Conflict();
    }

    /// <summary>Moves the durable cursor only after every declared message on that exact page has been accounted for.</summary>
    [HttpPost("commit-page")]
    public async Task<IActionResult> CommitPage(Guid id, CommitMailboxPage request, CancellationToken token) {
        if (!Enabled || !IsLease(request.Lease))
            return Conflict();
        if (request.PageId == Guid.Empty)
            return BadRequest();

        return await jobs.CommitMailboxPageAsync(id, request, WorkerSid, Settings, token) ? NoContent() : Conflict();
    }

    /// <summary>Processes persisted evidence in the owning API, then acknowledges the Scheduler's completed polling lease.</summary>
    [HttpPost("finish")]
    public async Task<ActionResult<JobReceipt>> Finish(Guid id, JobLease lease, CancellationToken token) {
        if (!Enabled || !IsLease(lease))
            return Conflict();

        // Decision application is independently idempotent and uses the existing review gate.
        // On receipt replay no additional application is needed.
        if (await jobs.CheckLeaseAsync(id, lease, WorkerSid, false, token) is not null &&
            (await jobs.GetAsync(id, token))?.JobType == ScheduledJobType.PollValidationMailbox)
            await inbox.ProcessPendingAsync(token);

        var receipt = await jobs.CompleteMailboxAsync(id, lease, WorkerSid, Settings.ExecutionStamp(), token);
        return receipt is null ? Conflict() : Ok(receipt);
    }

    private static bool IsLease(JobLease? lease) =>
        lease is not null && lease.InstanceId != Guid.Empty && lease.OperationId != Guid.Empty && lease.LeaseId != Guid.Empty;

    private static bool IsTransportId(string? value) =>
        value is { Length: > 0 and <= 1024 } && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '/' or '+' or '=' or '-' or '_');
}
