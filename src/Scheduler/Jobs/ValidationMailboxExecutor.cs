using System.Net;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Retrieves validation evidence from Graph and submits each declared page through the lease-scoped API.</summary>
internal sealed class ValidationMailboxExecutor(ProductCatalogueClient client, IValidationMailbox mailbox,
    ValidationEmailOptions settings, IValidationEmailParser parser, TimeProvider clock)
{
    internal async Task<JobReceipt?> RunAsync(ClaimedJob job, CancellationToken token) {
        var plan = await client.PrepareMailboxAsync(job, token);
        if (plan is null)
            return null;
        if (!string.Equals(plan.ConfigurationStamp, settings.ExecutionStamp(), StringComparison.Ordinal))
            throw new InvalidOperationException("The Scheduler mailbox or trust configuration differs from the API.");

        if (plan.ReadGraph) {
            var cursor = plan.Cursor;
            for (var index = 0; index < 20; index++) {
                ValidationMailboxPage page;
                try {
                    page = await mailbox.ReadPageAsync(cursor, plan.InitialFromUtc, token);
                }
                catch (ValidationDeltaExpiredException) when (cursor is not null) {
                    var reset = new BeginMailboxPage(job.Lease, Guid.NewGuid(), cursor, null, Complete: true, Reset: true, MessageIds: []);
                    if (!await client.BeginMailboxPageAsync(job, reset, token) ||
                        !await client.CommitMailboxPageAsync(job, new(job.Lease, reset.PageId), token))
                        return null;
                    break;
                }

                var ids = page.MessageIds.Distinct(StringComparer.Ordinal).ToArray();
                var declaration = new BeginMailboxPage(job.Lease, Guid.NewGuid(), cursor, page.Cursor, page.Complete, Reset: false, ids);
                if (!await client.BeginMailboxPageAsync(job, declaration, token))
                    return null;
                foreach (var id in ids) {
                    ValidationEmailMessage message;
                    try {
                        message = await mailbox.ReadMessageAsync(id, token);
                    }
                    catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound) {
                        message = new(id, null, "", clock.GetUtcNow(), "Unavailable mailbox message", "", [], false, "MESSAGE_UNAVAILABLE");
                    }

                    if (!string.Equals(message.Id, id, StringComparison.Ordinal))
                        throw new InvalidDataException("A provider message did not match its declared immutable identity.");

                    var relevant = message.RetrievalProblem is not null || parser.IsRelevantSubject(message.Subject);
                    var evidence = new MailboxMessageEvidence(message.Id, relevant ? message.InternetMessageId : null,
                        relevant ? message.Sender : "", message.ReceivedAt, message.Subject, relevant ? message.Body : "",
                        relevant ? message.Attachments.Select(part => new MailboxEvidenceAttachment(part.Name, part.Content)).ToArray() : [],
                        relevant && message.TrustedSender, message.RetrievalProblem);
                    if (!await client.RecordMailboxEvidenceAsync(job, new(job.Lease, declaration.PageId, evidence), token))
                        return null;
                }

                if (!await client.CommitMailboxPageAsync(job, new(job.Lease, declaration.PageId), token))
                    return null;
                cursor = page.Cursor;
                if (page.Complete)
                    break;
            }
        }

        return await client.FinishMailboxAsync(job, token);
    }
}
