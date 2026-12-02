using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Scheduler.Execution;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Runs compiler or validation for the exact artifact and versions issued by ProductCatalogue.</summary>
internal sealed class EncMemberExecutor(ProductCatalogueClient client, IsoIec8211ExportEngine compiler, ISevenCsService validator, ILogger<EncMemberExecutor> logger)
{
    /// <summary>Executes a leased member operation and prepares its exact artifacts for the worker receipt.</summary>
    /// <param name="job">The fixed compiler reservation or validation input.</param>
    /// <param name="token">Cancels work when the lease or execution deadline expires.</param>
    /// <returns>The execution result, or null when the operation is no longer current.</returns>
    internal async Task<JobExecutionResult?> RunAsync(ClaimedJob job, CancellationToken token) {
        var plan = job.EncMember ?? throw new InvalidDataException("A versioned ENC member is required.");
        if (!IsDatasetName(plan.DatasetName) || !IsDatasetName(plan.SourceDatasetName) || plan.Edition <= plan.PublishedEdition ||
            plan.Update != 0 || plan.RevisionId == Guid.Empty || plan.PackageId == Guid.Empty ||
            plan.Specification is not ("S101" or "S57"))
            throw new InvalidDataException("Unsupported or incomplete ENC execution plan.");

        var root = Path.Combine(Path.GetTempPath(), "ProductCatalogueScheduler", job.Lease.LeaseId.ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var input = Path.Combine(root, "input");
            logger.LogInformation("Downloading job input. JobId: {JobId}. DatasetName: {DatasetName}. Specification: {Specification}.", job.JobId, plan.DatasetName, plan.Specification);
            await client.DownloadInputAsync(job, input, token);
            logger.LogInformation("Job input downloaded. JobId: {JobId}. Bytes: {Bytes}.", job.JobId, new FileInfo(input).Length);
            if (job.JobType == ScheduledJobType.ExportDataset) {
                var yaml = await File.ReadAllTextAsync(input, Encoding.Unicode, token);
                if (string.IsNullOrWhiteSpace(yaml) || plan.ExchangeSetId.HasValue)
                    throw new InvalidDataException("Compiler input must identify only the verified ENC snapshot.");

                logger.LogInformation("Compiler execution started. JobId: {JobId}. DatasetName: {DatasetName}. Edition: {Edition}. Update: {Update}.", job.JobId, plan.DatasetName, plan.Edition, plan.Update);
                var result = await compiler.ExportAsync(new(plan.DatasetName, Enum.Parse<ProductSpecification>(plan.Specification),
                    plan.Edition, plan.Update, root, yaml, SourceDatasetName: plan.SourceDatasetName), token);
                var parts = result.Artifacts.Select(a => new ProductCatalogueClient.EncPart(a.Kind.ToString(), a.FileName, a.Content)).ToArray();
                logger.LogInformation("Compiler execution completed. JobId: {JobId}. ArtifactCount: {ArtifactCount}.", job.JobId, parts.Length);
                return new(Parts: parts);
            }

            if (job.JobType != ScheduledJobType.ValidateDataset || plan.Specification != "S101" || !plan.ExchangeSetId.HasValue)
                throw new InvalidDataException("Validation requires an exact S-101 exchange set.");

            logger.LogInformation("Restoring validation input. JobId: {JobId}. DatasetName: {DatasetName}.", job.JobId, plan.DatasetName);
            await RestoreValidationDatasetAsync(plan, root, input, token);
            // The input route rechecks S-128. Confirm the local lease again before transferring bytes to the provider.
            if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 })
                return null;
            logger.LogInformation("SevenCs validation started. JobId: {JobId}. DatasetName: {DatasetName}.", job.JobId, plan.DatasetName);
            var validation = await validator.ValidateDatasetAsync(plan.DatasetName, ProductSpecification.S101, plan.Edition, plan.Update, root, token);
            var diagnostics = validation.Diagnostics.Where(a => a.Content.Length > 0)
                .Select(a => new ProductCatalogueClient.EncPart("ValidationDiagnostic", a.FileName, a.Content)).ToList();
            var passed = validation.Summary.Critical == 0;
            diagnostics.Add(new("ValidationDiagnostic", $"{plan.DatasetName}-validation-summary.json", JsonSerializer.SerializeToUtf8Bytes(validation.Summary)));
            logger.LogInformation("SevenCs validation completed. JobId: {JobId}. CriticalErrors: {CriticalErrors}. Passed: {Passed}. DiagnosticCount: {DiagnosticCount}.", job.JobId, validation.Summary.Critical, passed, diagnostics.Count);
            return new(Parts: diagnostics, ValidationPassed: passed);
        }
        finally {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                logger.LogWarning("Execution workspace could not be removed. JobId: {JobId}. FailureType: {FailureType}.", job.JobId, exception.GetType().Name);
            }
        }
    }

    private static async Task RestoreValidationDatasetAsync(EncMemberPlan plan, string root, string inputPath, CancellationToken token) {
        var target = ExportOutputPath.GetS101DatasetFilesDirectory(root, plan.DatasetName, plan.Edition, plan.Update);
        Directory.CreateDirectory(target);

        // SevenCs needs only the requested base dataset. Never expand untrusted paths or unrelated archive entries.
        var name = $"{plan.DatasetName}.000";
        using var archive = ZipFile.OpenRead(inputPath);
        var matches = archive.Entries.Where(entry => string.Equals(entry.FullName.Replace('\\', '/'),
            $"S100_ROOT/S-101/DATASET_FILES/{name}", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches is not [{ Length: > 0 and <= 256 * 1024 * 1024 } entry])
            throw new InvalidDataException("The validation input does not contain one bounded base dataset.");
        await using var source = entry.Open();
        await using var destination = File.Create(Path.Combine(target, name));
        await source.CopyToAsync(destination, token);
    }

    private static bool IsDatasetName(string value) =>
        value.Length is > 0 and <= 64 && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');
}
