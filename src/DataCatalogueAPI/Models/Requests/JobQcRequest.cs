using System.Text.Json.Serialization;

namespace DataCatalague.Api.Models.V1;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JobQcRequest(string? Action, string? ExpectedRevision, string? Reason);
