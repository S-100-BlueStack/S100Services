using System.Text.Json.Serialization;

namespace DataCatalague.Api.Models.V1;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JobStatusRequest(string? Status, string? ExpectedRevision);
