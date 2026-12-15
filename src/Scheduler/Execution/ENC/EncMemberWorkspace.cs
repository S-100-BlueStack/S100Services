using ProductCatalogue.Contracts;

namespace ProductCatalogue.Scheduler.Execution.ENC;

/// <summary>Shares the verified member input and lease-scoped workspace lifecycle between export and validation.</summary>
internal static class EncMemberWorkspace
{
    /// <summary>Validates the member reservation, creates its private workspace and downloads the assigned input.</summary>
    /// <param name="client">Authenticated API client for the exact leased input.</param>
    /// <param name="job">The leased member operation.</param>
    /// <param name="inputFileName">Fixed local filename selected by the calling job.</param>
    /// <param name="logger">Reports workspace and download progress.</param>
    /// <param name="token">Cancels the input transfer on lease expiry or shutdown.</param>
    /// <returns>The validated plan, workspace root and downloaded input path.</returns>
    /// <exception cref="InvalidDataException">The member plan is missing or unsupported.</exception>
    internal static async Task<(EncMemberPlan Plan, string Root, string Input)> PrepareAsync(ProductCatalogueClient client, ClaimedJob job, string inputFileName, ILogger logger, CancellationToken token) {
        var plan = job.EncMember ?? throw new InvalidDataException("A versioned ENC member is required.");
        if (!IsDatasetName(plan.DatasetName) || !IsDatasetName(plan.SourceDatasetName) || plan.Edition <= plan.PublishedEdition ||
            plan.Update != 0 || plan.SnapshotId == Guid.Empty || plan.CandidateId == Guid.Empty || plan.PackageId == Guid.Empty ||
            plan.Specification is not ("S101" or "S57"))
            throw new InvalidDataException("Unsupported or incomplete ENC execution plan.");

        var root = GetWorkspacePath(job.Lease.LeaseId);
        Directory.CreateDirectory(root);
        logger.LogInformation("ENC job workspace created. JobId: {JobId}. Attempt: {Attempt}. WorkspacePath: {WorkspacePath}.", job.JobId, job.Attempt, root);
        var input = Path.Combine(root, inputFileName);
        logger.LogInformation("Downloading job input. JobId: {JobId}. DatasetName: {DatasetName}. Specification: {Specification}.", job.JobId, plan.DatasetName, plan.Specification);
        await client.DownloadInputAsync(job, input, token);
        logger.LogInformation("Job input downloaded. JobId: {JobId}. Bytes: {Bytes}.", job.JobId, new FileInfo(input).Length);
        return (plan, root, input);
    }

    /// <summary>Returns the private workspace for a single API-issued execution attempt.</summary>
    /// <param name="leaseId">Unique lease identifier; retries never share local output.</param>
    /// <returns>Absolute workspace path under the current account's temporary directory.</returns>
    internal static string GetWorkspacePath(Guid leaseId) => Path.Combine(Path.GetTempPath(), "ProductCatalogueScheduler", leaseId.ToString("N"));

    /// <summary>Removes a workspace only after the API confirms a successful outcome.</summary>
    /// <param name="root">Private workspace belonging to this attempt.</param>
    /// <param name="completed">True only for a confirmed success without critical validation findings.</param>
    /// <param name="logger">Reports retention or cleanup without reading file contents.</param>
    /// <param name="jobId">Job associated with the workspace.</param>
    internal static void FinalizeWorkspace(string root, bool completed, ILogger logger, Guid jobId) {
        if (!Directory.Exists(root))
            return;
        if (!completed) {
            logger.LogWarning("ENC job workspace retained for inspection. JobId: {JobId}. WorkspacePath: {WorkspacePath}.", jobId, root);
            return;
        }
        try { Directory.Delete(root, recursive: true); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            logger.LogWarning("Execution workspace could not be removed. JobId: {JobId}. WorkspacePath: {WorkspacePath}. FailureType: {FailureType}.", jobId, root, exception.GetType().Name);
        }
    }

    /// <summary>Restricts dataset names to safe local path components.</summary>
    private static bool IsDatasetName(string value) =>
        value.Length is > 0 and <= 64 && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');
}
