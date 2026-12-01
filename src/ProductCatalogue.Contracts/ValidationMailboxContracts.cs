namespace ProductCatalogueAPI.Services.ValidationEmail;

/// <summary>A bounded synchronization page. Its cursor is committed only after durable ingestion.</summary>
/// <param name="MessageIds">Immutable case-sensitive IDs; removals are ignored.</param>
/// <param name="Cursor">Opaque nextLink or deltaLink, validated before following.</param>
/// <param name="Complete">True only at the end of a delta round.</param>
public sealed record ValidationMailboxPage(string[] MessageIds, string Cursor, bool Complete);

/// <summary>Read-only mailbox abstraction for Graph or an alternate hosting environment.</summary>
public interface IValidationMailbox
{
    /// <summary>Reads a bounded page from an initial date or an opaque durable cursor.</summary>
    Task<ValidationMailboxPage> ReadPageAsync(string? cursor, DateTimeOffset initialFrom, CancellationToken cancellationToken);
    /// <summary>Reads a message and reports without changing mailbox state.</summary>
    Task<ValidationEmailMessage> ReadMessageAsync(string id, CancellationToken cancellationToken);
}

/// <summary>Signals an expired delta token; resynchronization retains the original initial boundary.</summary>
public sealed class ValidationDeltaExpiredException : Exception;
