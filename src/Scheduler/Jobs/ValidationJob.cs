using System.IO.Compression;
using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Scheduler.Execution;
using ProductCatalogue.Scheduler.Execution.ENC;

namespace ProductCatalogue.Scheduler.Jobs;

/// <summary>Validates the exact ENC exchange set reserved by ProductCatalogue.</summary>
/// <param name="client">Authenticated API client for input and lease verification.</param>
/// <param name="validator">SevenCs validation provider.</param>
/// <param name="logger">Reports validation progress and diagnostic counts.</param>
internal sealed class ValidationJob(ProductCatalogueClient client, ISevenCsService validator, ILogger<ValidationJob> logger)
{
    /// <summary>Restores the verified exchange set, confirms the lease and prepares the validation result.</summary>
    /// <param name="job">The leased validation attempt.</param>
    /// <param name="token">Cancels work when the lease or execution deadline expires.</param>
    /// <returns>The validation diagnostics, or null if the lease is no longer current.</returns>
    internal async Task<JobExecutionResult?> RunAsync(ClaimedJob job, CancellationToken token) {
        var (plan, root, input) = await EncMemberWorkspace.PrepareAsync(client, job, "exchange-set.zip", logger, token);
        if (job.JobType != ScheduledJobType.ValidateDataset || plan.Specification is not ("S101" or "S57") || !plan.ExchangeSetId.HasValue)
            throw new InvalidDataException("Validation requires an exact ENC exchange set.");

        logger.LogInformation("Restoring validation input. JobId: {JobId}. DatasetName: {DatasetName}.", job.JobId, plan.DatasetName);
        await RestoreValidationDatasetAsync(plan, root, input, token);
        // The input route rechecks S-128. Confirm the local lease again before transferring bytes to the provider.
        if (await client.CheckAsync(job, renew: false, token) is not { LeaseLifetime.Ticks: > 0 })
            return null;
        logger.LogInformation("SevenCs validation started. JobId: {JobId}. DatasetName: {DatasetName}.", job.JobId, plan.DatasetName);
        var specification = plan.Specification == "S101" ? ProductSpecification.S101 : ProductSpecification.S57;
        var validation = await validator.ValidateDatasetAsync(plan.DatasetName, specification, plan.Edition, plan.Update, root, token);
        var diagnostics = validation.Diagnostics.Where(a => a.Content.Length > 0)
            .Select(a => new ProductCatalogueClient.EncPart("ValidationDiagnostic", a.FileName, a.Content)).ToList();
        var passed = validation.Summary.Critical == 0;
        diagnostics.Add(new("ValidationDiagnostic", $"{plan.DatasetName}-validation-summary.json", JsonSerializer.SerializeToUtf8Bytes(validation.Summary)));
        logger.LogInformation("SevenCs validation completed. JobId: {JobId}. CriticalErrors: {CriticalErrors}. Passed: {Passed}. DiagnosticCount: {DiagnosticCount}.", job.JobId, validation.Summary.Critical, passed, diagnostics.Count);
        return new(Parts: diagnostics, ValidationPassed: passed);
    }

    /// <summary>Restores the exact reserved base cell from the validated ENC archive without expanding archive paths.</summary>
    /// <param name="plan">The immutable candidate identity.</param>
    /// <param name="root">Private lease workspace.</param>
    /// <param name="inputPath">Downloaded exchange-set ZIP.</param>
    /// <param name="token">Cancels restoration.</param>
    internal static async Task RestoreValidationDatasetAsync(EncMemberPlan plan, string root, string inputPath, CancellationToken token) {
        var target = plan.Specification switch {
            "S101" => ExportOutputPath.GetS101DatasetFilesDirectory(root, plan.DatasetName, plan.Edition, plan.Update),
            "S57" => ExportOutputPath.GetCandidateDirectory(root, plan.DatasetName, ProductSpecification.S57, plan.Edition, plan.Update),
            _ => throw new NotImplementedException($"Validation is not implemented for {plan.Specification}.")
        };
        Directory.CreateDirectory(target);

        // SevenCs needs only the requested base dataset. Never expand untrusted paths or unrelated archive entries.
        var name = $"{plan.DatasetName}.000";
        using var archive = ZipFile.OpenRead(inputPath);
        var matches = archive.Entries.Where(entry => {
            var path = entry.FullName.Replace('\\', '/');
            return plan.Specification == "S101"
                ? path.Equals($"S100_ROOT/S-101/DATASET_FILES/{name}", StringComparison.OrdinalIgnoreCase)
                : path.StartsWith("ENC_ROOT/", StringComparison.OrdinalIgnoreCase) &&
                    !path.Split('/').Any(part => part is "." or ".." || part.Contains(':')) &&
                    path[(path.LastIndexOf('/') + 1)..].Equals(name, StringComparison.OrdinalIgnoreCase);
        }).Take(2).ToArray();
        if (matches is not [{ Length: > 0 and <= 256 * 1024 * 1024 } entry])
            throw new InvalidDataException("The validation input does not contain one bounded base dataset.");
        await using var source = entry.Open();
        await using var destination = File.Create(Path.Combine(target, name));
        await source.CopyToAsync(destination, token);
    }
}
