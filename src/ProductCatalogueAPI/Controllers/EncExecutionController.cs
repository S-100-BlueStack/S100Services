using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Lease-scoped input and result endpoints for one immutable ENC member operation.</summary>
[ApiController]
[Authorize("productmanager:execute")]
[Route("jobs/{id:guid}/enc")]
public sealed class EncExecutionController(ScheduledJobRepository jobs, EncCatalogueVersionFence catalogue) : ControllerBase
{
    private const long MaximumRequestBytes = 512L * 1024 * 1024;

    /// <summary>Streams only the snapshot or exchange set bound to this live operation.</summary>
    [HttpPost("input")]
    public async Task<IActionResult> DownloadInput(Guid id, JobLease lease, CancellationToken token) {
        if (await jobs.CheckLeaseAsync(id, lease, WorkerSid, false, token) is null)
            return Conflict();

        var plan = await jobs.ReadEncPlanAsync(id, token);
        if (plan is null)
            return Conflict();
        if (!await catalogue.IsCurrentAsync(id, plan, token)) {
            await jobs.SupersedeEncAsync(id, lease, WorkerSid, token);
            return Conflict("The reserved source mapping or published version changed.");
        }

        Response.ContentType = "application/octet-stream";
        return await jobs.StreamEncInputAsync(id, lease, WorkerSid, Response.Body, token) ? new EmptyResult() : Conflict();
    }

    /// <summary>Commits the output files and validation outcome for exactly the supplied attempt.</summary>
    [HttpPost("result")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaximumRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumRequestBytes)]
    public async Task<ActionResult<JobReceipt>> Result(Guid id, [FromForm] EncCompletion result, CancellationToken token) {
        if (id == Guid.Empty || result.InstanceId == Guid.Empty || result.OperationId == Guid.Empty || result.LeaseId == Guid.Empty)
            return BadRequest();

        var plan = await jobs.ReadEncPlanAsync(id, token);
        if (plan is null)
            return Conflict();

        var outputs = Request.Form.Files;
        if (outputs.Count > 10 || outputs.Sum(file => file.Length) > MaximumRequestBytes ||
            outputs.Any(file => file.Length <= 0 || !IsSafeFileName(file.FileName) || !IsKnownKind(file.Name)) ||
            outputs.Select(file => $"{file.Name}/{file.FileName}").Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputs.Count ||
            outputs.Where(file => file.Name != "ValidationDiagnostic").GroupBy(file => file.Name, StringComparer.Ordinal).Any(group => group.Count() > 1))
            return BadRequest("Invalid or oversized ENC result files.");

        var parts = new List<ScheduledJobRepository.EncOutput>(outputs.Count);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData([(byte)(result.ValidationPassed == true ? 1 : result.ValidationPassed == false ? 2 : 0)]);
        foreach (var file in outputs.OrderBy(file => file.Name, StringComparer.Ordinal).ThenBy(file => file.FileName, StringComparer.Ordinal)) {
            await using var stream = file.OpenReadStream();
            if (file.Name == "ExchangeSet") {
                try {
                    _ = ValidationOutgoingManifest.Read(stream, plan.Specification, plan.DatasetName, plan.Update);
                    stream.Position = 0;
                    await EncExchangeSetVersion.VerifyAsync(stream, plan, token);
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException or System.Xml.XmlException) {
                    return BadRequest("The compiled exchange set does not match the reserved dataset.");
                }
                stream.Position = 0;
            }

            var hash = await SHA256.HashDataAsync(stream, token);
            digest.AppendData(Encoding.UTF8.GetBytes($"{file.Name}/{file.FileName}\n"));
            digest.AppendData(hash);
            parts.Add(new(file.Name, file.FileName, file, hash));
        }

        if (result.ValidationPassed is null && plan.Specification == "S101" &&
            parts.SingleOrDefault(part => part.Kind == "CatalogueSignature") is { } signature &&
            parts.SingleOrDefault(part => part.Kind == "ExchangeSet") is { } exchangeSet) {
            await using var stream = exchangeSet.File.OpenReadStream();
            if (!await EncExchangeSetVersion.HasSignatureAsync(stream, signature.Sha256, token))
                return BadRequest("The catalogue signature does not match the compiled exchange set.");
        }

        var lease = new JobLease(result.InstanceId, result.OperationId, result.LeaseId);
        var matches = await catalogue.IsCurrentAsync(id, plan, token);
        var receipt = await jobs.SubmitEncAsync(id, lease, WorkerSid, matches,
            result.ValidationPassed, parts, digest.GetHashAndReset(), token);
        if (receipt is null && !matches)
            await jobs.SupersedeEncAsync(id, lease, WorkerSid, token);
        return receipt is null ? Conflict() : Ok(receipt);
    }

    private string WorkerSid => User.FindFirstValue(ClaimTypes.PrimarySid)!;

    private static bool IsSafeFileName(string name) =>
        name.Length is > 0 and <= 200 && name is not ("." or "..") &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-');

    private static bool IsKnownKind(string kind) =>
        kind is "ExchangeSet" or "CompilerIndex" or "CatalogueSignature" or "ValidationDiagnostic";

    /// <summary>Identifies one live execution and optionally reports a validator decision.</summary>
    public sealed class EncCompletion
    {
        /// <summary>Instance identity paired with the authenticated worker account.</summary>
        public Guid InstanceId { get; set; }
        /// <summary>Operation persisted by the API.</summary>
        public Guid OperationId { get; set; }
        /// <summary>Current lease for the operation.</summary>
        public Guid LeaseId { get; set; }
        /// <summary>Validation outcome, absent for compile jobs.</summary>
        public bool? ValidationPassed { get; set; }
    }
}
