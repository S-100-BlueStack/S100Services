namespace ProductCatalogueAPI.Data.Models;

/// <summary>Captures the catalogue version and snapshot edition before reserving both ENC members atomically.</summary>
internal sealed record EncQueueReservation(EncQueueMember S101, EncQueueMember S57, int MaxAttempts);

/// <summary>Matches both the published version and target used when preparing the immutable snapshot.</summary>
internal sealed record EncQueueMember(int PublishedEdition, int PublishedUpdate, int TargetEdition);
