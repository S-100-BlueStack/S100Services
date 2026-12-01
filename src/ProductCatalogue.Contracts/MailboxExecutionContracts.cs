namespace ProductCatalogue.Contracts;

/// <summary>Authoritative polling checkpoint and mailbox configuration identity for one leased Scheduler attempt.</summary>
/// <param name="ReadGraph">Whether a live mailbox poll is due.</param>
/// <param name="ConfigurationStamp">Non-secret fingerprint of the authoritative mailbox and trust policy.</param>
/// <param name="InitialFromUtc">Original lookback retained during delta reset.</param>
/// <param name="Cursor">Opaque Graph cursor. It must not be logged.</param>
public sealed record MailboxExecutionPlan(bool ReadGraph, string ConfigurationStamp, DateTimeOffset InitialFromUtc, string? Cursor);

/// <summary>Declares every immutable message ID on one Graph page before the API can advance its cursor.</summary>
public sealed record BeginMailboxPage(JobLease Lease, Guid PageId, string? ExpectedCursor, string? NextCursor,
    bool Complete, bool Reset, string[] MessageIds);

/// <summary>Transports one bounded attachment retrieved by the Scheduler's trusted Graph adapter.</summary>
public sealed record MailboxEvidenceAttachment(string Name, byte[] Content);

/// <summary>Transports bounded normalized mailbox evidence without provider credentials.</summary>
public sealed record MailboxMessageEvidence(string Id, string? InternetMessageId, string Sender, DateTimeOffset ReceivedAt,
    string Subject, string Body, MailboxEvidenceAttachment[] Attachments, bool TrustedSender, string? RetrievalProblem);

/// <summary>Records one declared page message under its exact attempt.</summary>
public sealed record RecordMailboxEvidence(JobLease Lease, Guid PageId, MailboxMessageEvidence Message);

/// <summary>Finalizes the declared page after every message has been accounted for.</summary>
public sealed record CommitMailboxPage(JobLease Lease, Guid PageId);
