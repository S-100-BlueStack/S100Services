using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Services.Scheduling;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.Production.WorkflowConflict;

namespace ProductCatalogueAPI.Production;

public sealed partial class PackageWorkflow
{
    /// <summary>Confirm native evidence outside SQL, then recheck the original lease and current identities under lock.</summary>
    internal async Task<JobReceipt> Complete(Guid id, CompleteJobRequest request, string actor, CancellationToken token) {
        var digest = Hash(request);
        if (await store.Run(token, s => s.Replay(id, request.Lease, actor, digest), true) is { } known) return known;
        var job = await Inspect(id, request.Lease, actor, token);
        var count = new object?[] { request.Snapshot, request.Transfers, request.Changes, request.BathymetricChanges }.Count(x => x != null);
        Require(count == (job.JobType == CatalogueDataset ? 0 : 1));
        if (job.JobType == CatalogueDataset) await Confirm(job, token);
        return await store.Run(token, async sql => {
            if (await sql.Replay(id, request.Lease, actor, digest) is { } replay) return replay;
            var j = await sql.JobById(id);
            j.Check(request.Lease, actor, await sql.Now());
            if (j.JobType is DetectENCChanges or DetectBathymetricSurfaceChanges) await Scan(sql, j, request);
            else if (j.IsPublication && request.Transfers is { } outcomes) {
                // Transport may already be irreversible. Retain the outcome even if the configured profile changed.
                var p = await sql.Load(j.PackageId!.Value);
                Require(p.Identities.SequenceEqual(j.Plan.Candidates!));
                await Transfers(sql, p, j, outcomes);
            }
            else {
                Require(j.PackageId.HasValue);
                var p = await Fence(sql, j, catalogue.Members);
                if (j.JobType == CatalogueDataset) {
                    if (j.Plan.Mode == SendToIcEncMode.Live) Require(Catalogue.Membership.Matches(p, catalogue.Members, true));
                    await FinalizeRegistration(sql, j, p);
                }
                else if (j.Plan.Snapshot != null && request.Snapshot != null) await Snapshot(sql, p, j, request.Snapshot);
                else throw new WorkflowConflict();
            }
            return await Finish(sql, j, digest);
        });
    }

    private sealed record Upload(string Kind, string FileName, byte[] Content, string Sha256);

    internal static bool SafeName(string? name) => name is { Length: > 0 and <= 200 } && name is not ("." or "..") &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>Validate the leased output before opening the write transaction. Replay compares the exact ordered file digests.</summary>
    internal async Task<JobReceipt> Uploads(Guid id, JobLease lease, string actor, bool? passed, IFormFileCollection files, CancellationToken token) {
        if (files.Count > 10 || files.Sum(x => x.Length) > 512L * 1024 * 1024 || files.Any(f => !SafeName(f.FileName) || f.Length <= 0 ||
            f.Length > 256L * 1024 * 1024 || f.Name == "validationReport" && f.Length > 32 * 1024 * 1024) ||
            files.Select(x => x.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
            throw new InvalidDataException();
        var outputs = new List<Upload>();
        foreach (var f in files.OrderBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.FileName, StringComparer.Ordinal)) {
            var bytes = new byte[checked((int)f.Length)];
            await using var stream = f.OpenReadStream();
            await stream.ReadExactlyAsync(bytes, token);
            outputs.Add(new(f.Name, f.FileName, bytes, Convert.ToHexString(SHA256.HashData(bytes))));
        }
        var digest = Hash(new { passed, files = outputs.Select(x => new { x.Kind, x.FileName, x.Sha256 }) });
        if (await store.Run(token, s => s.Replay(id, lease, actor, digest), true) is { } known) return known;
        var job = await Inspect(id, lease, actor, token);
        BathymetricValidatedEvidence? evidence = null;
        if (job.Plan.Producer is { } plan) {
            if (!passed.HasValue || (passed.Value ? outputs.Select(x => x.Kind).SequenceEqual(["exchangeSet", "validationReport"]) == false
                : outputs.Count > 1 || outputs.Any(x => x.Kind != "validationReport"))) throw new InvalidDataException();
            if (outputs.Any(x => !x.FileName.EndsWith(x.Kind == "exchangeSet" ? ".zip" : ".vld", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException();
            if (passed.Value) {
                var exchange = outputs[0];
                var report = outputs[1];
                using var buffer = new MemoryStream(exchange.Content, false);
                using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
                if (await BathymetricExchangeSet.ReadEditionAsync(zip, plan.DatasetName, token) != plan.Edition) throw new InvalidDataException();
                if (verifier == null) throw new BathymetricValidationUnavailableException();
                var metadata = await verifier.VerifyAsync(plan, exchange.Content, report.Content, token);
                if (metadata == null || metadata.IssueDate == default) throw new InvalidDataException();
                evidence = new(metadata, exchange.Sha256, report.Sha256);
            }
        }
        else if (job.Plan.Member is { } member) {
            if (job.JobType == ValidateDataset) {
                if (!passed.HasValue || outputs.Count == 0 || outputs.Any(x => x.Kind != "ValidationDiagnostic")) throw new InvalidDataException();
                var summary = outputs.SingleOrDefault(x => x.FileName == $"{member.DatasetName}-validation-summary.json") ?? throw new InvalidDataException();
                using var json = JsonDocument.Parse(summary.Content);
                if (!json.RootElement.TryGetProperty("numCritical", out var critical) || !critical.TryGetInt32(out var count) || count < 0 ||
                    passed.Value != (count == 0)) throw new InvalidDataException();
            }
            else {
                string[] expected = member.Specification == "S101" ? ["CatalogueSignature", "CompilerIndex", "ExchangeSet"] : ["ExchangeSet"];
                if (passed.HasValue || !outputs.Select(x => x.Kind).SequenceEqual(expected)) throw new InvalidDataException();
                var exchange = outputs[^1].Content;
                _ = ValidationOutgoingManifest.Read(exchange, member.Specification, member.DatasetName, member.Update);
                if (member.Specification == "S101") {
                    using var input = new MemoryStream(exchange, false);
                    if (!EncExchangeSetIntegrity.HasRequiredCatalogue(input)) throw new InvalidDataException();
                    input.Position = 0;
                    if (!await EncExchangeSetIntegrity.HasSignatureAsync(input, Convert.FromHexString(outputs[0].Sha256), token))
                        throw new InvalidDataException();
                }
            }
        }
        else throw new WorkflowConflict();

        return await store.Run(token, async sql => {
            if (await sql.Replay(id, lease, actor, digest) is { } replay) return replay;
            var j = await sql.JobById(id);
            j.Check(lease, actor, await sql.Now());
            var p = await Fence(sql, j, catalogue.Members);
            var candidate = j.CandidateId!.Value;
            foreach (var file in outputs)
                await sql.Exec("""
                    INSERT dbo.CandidateArtifact(artifact_id,candidate_id,kind,file_name,content,sha256)
                    VALUES(NEWID(),@candidate,@kind,@FileName,@Content,@Sha256)
                    """, new {
                    candidate,
                    kind = file.Kind switch { "exchangeSet" => "ExchangeSet", "validationReport" => "ValidationReport", _ => file.Kind },
                    file.FileName,
                    file.Content,
                    file.Sha256
                });
            var validate = j.JobType == ExportDataset && j.Plan.Member!.Specification == "S101";
            var status = validate ? LifecycleStatus.Exported : passed == false ? LifecycleStatus.Error : LifecycleStatus.ReadyForDistribution;
            await sql.Exec("""
                UPDATE dbo.Candidate SET validation_passed=@passed,status=@status,registration_evidence=@registration WHERE candidate_id=@candidate
                """, new { passed, status, candidate, registration = evidence == null ? null : JsonSerializer.Serialize(evidence) });
            if (validate) {
                var updated = await sql.Load(p.PackageId);
                await Validate(sql, updated, updated.Primary);
            }
            return await Finish(sql, j, digest);
        });
    }
}