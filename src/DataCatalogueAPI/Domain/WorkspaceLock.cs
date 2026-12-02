using System.Text.Json;

namespace DataCatalague.Api.Domain;

internal static class WorkspaceAccount
{
    // Match the catalogue's existing PROD convention without accepting arbitrary domains.
    private const string TrustedPrefix = @"PROD\";
    internal const int MaximumLength = 16;

    internal static string? FromPrincipalName(string? name) =>
        name is not null && name.StartsWith(TrustedPrefix, StringComparison.OrdinalIgnoreCase)
            ? Normalize(name[TrustedPrefix.Length..]) : null;

    internal static string? Normalize(string? account) {
        if (account is null || account.Length is < 2 or > MaximumLength || account[0] is not ('b' or 'B')) { return null; }
        foreach (var digit in account.AsSpan(1)) {
            if (!char.IsAsciiDigit(digit)) { return null; }
        }
        return account.ToLowerInvariant();
    }

    internal static string Qualify(string owner) => TrustedPrefix + owner;
}

/// <summary>Distinguishes an omitted claim precondition from an explicitly observed unlocked row.</summary>
internal readonly record struct WorkspaceLockExpectation(bool IsSpecified, string? Owner)
{
    internal static WorkspaceLockExpectation Parse(JsonElement body) {
        if (body.ValueKind == JsonValueKind.Undefined) { return default; }
        if (body.ValueKind != JsonValueKind.Object) { throw new InvalidDataException("Supply a JSON object with an optional expectedOwner."); }

        WorkspaceLockExpectation result = default;
        foreach (var property in body.EnumerateObject()) {
            if (result.IsSpecified || !property.NameEquals("expectedOwner")) {
                throw new InvalidDataException("Only one expectedOwner property is supported.");
            }
            if (property.Value.ValueKind == JsonValueKind.Null) {
                result = new(true, null);
                continue;
            }
            var owner = property.Value.ValueKind == JsonValueKind.String ? WorkspaceAccount.Normalize(property.Value.GetString()) : null;
            result = new(true, owner ?? throw new InvalidDataException("expectedOwner must be a B-number or null."));
        }
        return result;
    }

    internal string? Resolve(string? current, string caller, bool claim) {
        if (current == caller) { return claim ? current : null; }
        if (claim) {
            if (this.IsSpecified && current != this.Owner) {
                throw new WorkspaceConflictException("Workspace ownership changed. Read the current owner and confirm again.");
            }
            return caller;
        }
        if (current is not null) { throw new WorkspaceConflictException("Only the current Workspace owner can release it."); }
        return null;
    }
}
