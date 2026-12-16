using System.IO.Compression;
using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using static ProductCatalogue.Contracts.ScheduledJobType;

namespace ProductCatalogueAPI.Services.Artifacts;

/// <summary>Checks leased compiler and external producer evidence before storing files.</summary>
public sealed class ArtifactValidator(IBathymetricValidationVerifier? verifier = null)
{
    /// <summary>Verify exchange and report evidence against the exact producer or compiler reservation.</summary>
    internal async Task<BathymetricValidatedEvidence?> VerifyAsync(Job job, IReadOnlyList<JobUpload> outputs, bool? passed, CancellationToken token) {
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
        return evidence;
    }
}
