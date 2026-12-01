using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Scheduling;

public sealed partial class ScheduledJobRepository
{
    /// <summary>Reads the reserved input version, including for safely replaying a completed receipt.</summary>
    internal async Task<EncMemberPlan?> ReadEncPlanAsync(Guid jobId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        return (await ReadEncRowAsync(db, null, jobId, requireCurrent: false, token))?.Plan();
    }

    /// <summary>Returns the two members recorded at the common snapshot reservation.</summary>
    internal async Task<EncMemberPlan[]> ReadEncPairAsync(Guid jobId, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        var exportJobs = await db.QueryAsync<Guid>(new CommandDefinition("""
            SELECT pair.export_job_id FROM dbo.ScheduledEncMember m
            JOIN dbo.ScheduledEncMember pair ON pair.package_id = m.package_id
            LEFT JOIN dbo.ScheduledEncValidation v ON v.export_job_id = m.export_job_id AND v.validation_job_id = @JobId
            WHERE (m.export_job_id = @JobId OR v.validation_job_id = @JobId)
              AND pair.revision_id = (SELECT TOP (1) newer.revision_id FROM dbo.ScheduledEncMember newer
                  JOIN dbo.ProductRevision r ON r.product_revision_id = newer.revision_id
                  WHERE newer.package_id = pair.package_id AND newer.track_id = pair.track_id
                  ORDER BY r.created_at_utc DESC, r.product_revision_id DESC);
            """, new { JobId = jobId }, cancellationToken: token));
        var pair = new List<EncMemberPlan>(2);
        foreach (var exportJob in exportJobs) {
            var member = await ReadEncRowAsync(db, null, exportJob, requireCurrent: false, token);
            if (member is not null)
                pair.Add(member.Plan());
        }
        return [.. pair];
    }

    /// <summary>Ends a still-owned attempt after the API observed a changed authoritative catalogue version.</summary>
    internal async Task SupersedeEncAsync(Guid jobId, JobLease lease, string workerSid, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || !IsEncJob(job.JobType) ||
            !await OwnsAttemptAsync(db, tx, job, lease, workerSid, token))
            return;

        var now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return;
        var member = await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token);
        if (member is null && await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token, ignoreHold: true) is not null)
            return;
        if (member is not null)
            await SetEncStateAsync(db, tx, member, ProductState.Error, "ENC_SCHEDULED_CATALOGUE_CHANGED", token);
        await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Superseded, FailedReceipt, JobFailureCode.ExecutionFailed, token);
        await tx.CommitAsync(CancellationToken.None);
    }

    /// <summary>Streams the exact snapshot or validation input after checking ownership and workflow identity.</summary>
    internal async Task<bool> StreamEncInputAsync(Guid jobId, JobLease lease, string workerSid, Stream destination, CancellationToken token) {
        if (await CheckLeaseAsync(jobId, lease, workerSid, renew: false, token) is null)
            return false;

        // Both inputs are immutable after the short lease check. The worker must still prove
        // live ownership at every mutation, so a long download never blocks renewal or invalidation.
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT CONVERT(varbinary(max), r.dataset_yaml)
            FROM dbo.ScheduledEncMember m
            JOIN dbo.EncPackage ep ON ep.package_id = m.package_id
            JOIN dbo.ProductRevision r ON r.product_revision_id = m.revision_id
            WHERE m.export_job_id = @JobId
            UNION ALL
            SELECT a.content FROM dbo.ScheduledEncValidation v
            JOIN dbo.ScheduledEncMember m ON m.export_job_id = v.export_job_id
            JOIN dbo.ProductArtifact a ON a.product_artifact_id = v.exchange_set_id
                AND a.product_revision_id = m.revision_id AND a.product_export_track_id = m.track_id AND a.artifact_kind = 'ExchangeSet'
            WHERE v.validation_job_id = @JobId;
            """;
        command.Parameters.Add("@JobId", SqlDbType.UniqueIdentifier).Value = jobId;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleRow, token);
        if (!await reader.ReadAsync(token))
            return false;

        await using var source = reader.GetStream(0);
        await source.CopyToAsync(destination, token);
        return true;
    }

    /// <summary>Commits result bytes, domain state, a validation job when required, and the execution receipt together.</summary>
    internal async Task<JobReceipt?> SubmitEncAsync(Guid jobId, JobLease lease, string workerSid, bool catalogueMatches,
        bool? validationPassed, IReadOnlyList<EncOutput> outputs, byte[] resultHash, CancellationToken token) {
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var job = await LockJobAsync(db, tx, jobId, token);
        if (job is null || job.JobType is not (ScheduledJobType.ExportEncMember or ScheduledJobType.ValidateEncMember) ||
            job.OperationId != lease.OperationId || !await OwnsAttemptAsync(db, tx, job, lease, workerSid, token))
            return null;

        var previousResult = await db.QuerySingleOrDefaultAsync<byte[]>(new CommandDefinition("""
            SELECT result_sha256 FROM dbo.ScheduledEncReceipt WHERE lease_id = @LeaseId;
            """, new { lease.LeaseId }, tx, cancellationToken: token));
        if (previousResult is not null)
            return resultHash.AsSpan().SequenceEqual(previousResult) ? new(ScheduledJobState.Succeeded) : null;

        var member = await ReadEncRowAsync(db, tx, jobId, requireCurrent: true, token);
        var now = await UtcNowAsync(db, tx, token);
        if (member is null || !job.CanUse(lease, now) || !catalogueMatches)
            return null;

        var compile = job.JobType == ScheduledJobType.ExportEncMember;
        if ((compile && validationPassed.HasValue) || (!compile && !validationPassed.HasValue))
            return null;
        var requiredKinds = member.Specification == "S101"
            ? new[] { "CatalogueSignature", "CompilerIndex", "ExchangeSet" } : ["ExchangeSet"];
        if (compile && !outputs.Select(item => item.Kind).Order(StringComparer.Ordinal).SequenceEqual(requiredKinds)
            || !compile && outputs.Any(item => item.Kind != "ValidationDiagnostic"))
            return null;
        Guid? exchangeSet = null;
        foreach (var output in outputs) {
            var artifact = Guid.NewGuid();
            if (output.Kind == "ExchangeSet")
                exchangeSet = artifact;
            await InsertEncArtifactAsync(db, tx, member, artifact, output, token);
        }

        // Copying a large accepted request can outlast the lease inside the transaction.
        // Rechecking SQL UTC here rolls back every within-attempt blob on expiry.
        now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;
        var needsValidation = compile && member.Specification == "S101";
        var next = needsValidation ? ProductState.Validating
            : validationPassed == false ? ProductState.Error : ProductState.ReadyForDistribution;
        var stateHistory = await SetEncStateAsync(db, tx, member, next, validationPassed == false ? "SEVENCS_VALIDATION_FAILED" : null, token);
        await WriteEncHistoryAsync(db, tx, job, member, stateHistory, validationPassed == false, token);
        if (needsValidation && exchangeSet is Guid artifactId)
            await CreateValidationAsync(db, tx, jobId, member, artifactId, now, job.MaxAttempts, token);

        await db.ExecuteAsync(new CommandDefinition("""
            INSERT dbo.ScheduledEncReceipt(lease_id, result_sha256) VALUES (@LeaseId, @ResultHash);
            """, new { lease.LeaseId, ResultHash = resultHash }, tx, cancellationToken: token));
        now = await UtcNowAsync(db, tx, token);
        if (!job.CanUse(lease, now))
            return null;
        await ResolveAttemptAsync(db, tx, job, now, ScheduledJobState.Succeeded, CompletedReceipt, null, token);
        await tx.CommitAsync(CancellationToken.None);
        return new(ScheduledJobState.Succeeded);
    }

    private static async Task<ClaimedJob?> ClaimContractAsync(SqlConnection db, SqlTransaction tx, JobRow job, Guid instanceId, DateTimeOffset now, CancellationToken token) {
        var response = job.Claim(instanceId, now);
        if (!IsEncJob(job.JobType))
            return response;
        var member = await ReadEncRowAsync(db, tx, job.JobId, requireCurrent: true, token);
        return member is null ? null : response with { EncMember = member.Plan() };
    }

    private static Task<EncRow?> ReadEncRowAsync(SqlConnection db, SqlTransaction? tx, Guid jobId, bool requireCurrent, CancellationToken token, bool ignoreHold = false, bool ignoreWorkflowVersion = false) =>
        db.QuerySingleOrDefaultAsync<EncRow>(new CommandDefinition($"""
            SELECT m.package_id AS PackageId, COALESCE(ep.source_dataset_name, p.dataset_name) AS SourceDatasetName, p.dataset_name AS DatasetName,
                t.product_specification AS Specification, m.track_id AS TrackId, m.revision_id AS RevisionId,
                m.published_edition AS PublishedEdition, m.published_update AS PublishedUpdate,
                m.edition AS Edition, m.update_number AS [Update], COALESCE(v.workflow_version, m.workflow_version) AS WorkflowVersion,
                j.scan_through_utc AS SourceThroughUtc, v.exchange_set_id AS ExchangeSetId
            FROM dbo.ScheduledEncMember m
            JOIN dbo.ScheduledJob j ON j.job_id = @JobId
            LEFT JOIN dbo.ScheduledEncValidation v ON v.export_job_id = m.export_job_id AND v.validation_job_id = j.job_id
            {(requireCurrent ? "JOIN" : "LEFT JOIN")} dbo.EncPackage ep {(requireCurrent ? "WITH (UPDLOCK, HOLDLOCK)" : "")} ON ep.package_id = m.package_id
            JOIN dbo.ProductExportTrack t {(requireCurrent ? "WITH (UPDLOCK, HOLDLOCK)" : "")} ON t.product_export_track_id = m.track_id
            JOIN dbo.Product p ON p.product_id = t.product_id
            JOIN dbo.ProductRevision r ON r.product_revision_id = m.revision_id AND r.product_export_track_id = m.track_id
            WHERE (m.export_job_id = @JobId OR v.validation_job_id = @JobId)
              AND (@RequireCurrent = 0 OR (
                (t.product_specification = 'S101' AND p.dataset_name = ep.source_dataset_name AND ep.s101_discarded = 0
                 OR t.product_specification = 'S57' AND p.dataset_name = ep.s57_dataset_name AND ep.s57_discarded = 0)
                AND t.state = CASE WHEN m.export_job_id = @JobId THEN @Exporting ELSE @Validating END
                AND (@IgnoreWorkflowVersion = 1 OR t.row_version = COALESCE(v.workflow_version, m.workflow_version))
                AND t.candidate_edition = m.edition AND t.candidate_update = m.update_number
                AND m.revision_id = (SELECT TOP (1) latest.product_revision_id FROM dbo.ProductRevision latest WITH (UPDLOCK, HOLDLOCK)
                    WHERE latest.product_export_track_id = m.track_id ORDER BY created_at_utc DESC, product_revision_id DESC)
                AND t.published_edition = m.published_edition AND t.published_update = m.published_update
                AND (@IgnoreHold = 1 OR NOT EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WITH (UPDLOCK, HOLDLOCK)
                    WHERE h.product_export_track_id = m.track_id))
              ));
            """, new { JobId = jobId, RequireCurrent = requireCurrent, IgnoreHold = ignoreHold, IgnoreWorkflowVersion = ignoreWorkflowVersion, Exporting = ProductState.Exporting, Validating = ProductState.Validating },
            tx, cancellationToken: token));

    private static Task<Guid> SetEncStateAsync(SqlConnection db, SqlTransaction tx, EncRow member, ProductState state, string? errorCode, CancellationToken token) =>
        db.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            DECLARE @Now datetime2(7) = SYSUTCDATETIME(), @History uniqueidentifier = NEWID();
            UPDATE dbo.ProductExportTrack SET state = @State, updated_at_utc = @Now
            WHERE product_export_track_id = @TrackId;
            INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number,
                owner, occurred_at_utc, error_code, error_message)
            VALUES (@History, @TrackId, @State, @Edition, @Update, 'ENC Scheduler', @Now, @ErrorCode,
                CASE WHEN @ErrorCode = 'SEVENCS_VALIDATION_FAILED' THEN 'The validator reported critical findings.'
                     WHEN @ErrorCode IS NOT NULL THEN 'The ENC execution could not be completed.' END);
            SELECT @History;
            """, new { member.TrackId, State = state, member.Edition, member.Update, ErrorCode = errorCode }, tx, cancellationToken: token));

    private static Task WriteEncHistoryAsync(SqlConnection db, SqlTransaction tx, JobRow job, EncRow member, Guid stateHistory,
        bool findings, CancellationToken token) =>
        db.ExecuteAsync(new CommandDefinition("""
            DECLARE @At datetime2(7) = SYSUTCDATETIME();
            INSERT dbo.ProductHistoryEvent
                (Id, OperationId, StateRecordId, DatasetName, EventType, Outcome, Code, SafeMessage, JobId, ExportTarget,
                 CreatedAtUtc, UpdatedAtUtc, FinalizedAtUtc, OccurredAtUtc)
            VALUES (NEWID(), @OperationId, @StateHistory, @DatasetName, @EventType, @Outcome, @Code, @Message, @JobId,
                @Specification, @At, @At, @At, @At);
            """, new { job.OperationId, StateHistory = stateHistory, member.DatasetName,
                EventType = job.JobType == ScheduledJobType.ExportEncMember ? "Export" : "Validation",
                Outcome = findings ? "Failed" : "Succeeded", Code = findings ? "SEVENCS_VALIDATION_FAILED" : "OPERATION_SUCCEEDED",
                Message = findings ? "The validator reported critical findings." : "The operation completed successfully.",
                JobId = job.JobId.ToString("D"), member.Specification }, tx, cancellationToken: token));

    private static async Task InsertEncArtifactAsync(SqlConnection db, SqlTransaction tx, EncRow member, Guid id, EncOutput output, CancellationToken token) {
        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT dbo.ProductArtifact(product_artifact_id, product_export_track_id, product_revision_id, artifact_kind,
                file_name, media_type, content, sha256, created_at_utc)
            VALUES (@Id, @TrackId, @RevisionId, @Kind, @Name, @MediaType, @Content, @Sha256, SYSUTCDATETIME());
            """;
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@TrackId", SqlDbType.UniqueIdentifier).Value = member.TrackId;
        command.Parameters.Add("@RevisionId", SqlDbType.UniqueIdentifier).Value = member.RevisionId;
        command.Parameters.Add("@Kind", SqlDbType.VarChar, 32).Value = output.Kind;
        command.Parameters.Add("@Name", SqlDbType.NVarChar, 260).Value = output.Name;
        command.Parameters.Add("@MediaType", SqlDbType.NVarChar, 128).Value = output.Kind == "ExchangeSet" ? "application/zip" : "application/octet-stream";
        command.Parameters.Add("@Sha256", SqlDbType.Binary, 32).Value = output.Sha256;
        await using var input = output.File.OpenReadStream();
        command.Parameters.Add("@Content", SqlDbType.VarBinary, -1).Value = input;
        await command.ExecuteNonQueryAsync(token);
    }

    internal sealed record EncOutput(string Kind, string Name, IFormFile File, byte[] Sha256);

    private sealed class EncRow
    {
        public Guid PackageId { get; init; }
        public string SourceDatasetName { get; init; } = "";
        public string DatasetName { get; init; } = "";
        public string Specification { get; init; } = "";
        public Guid TrackId { get; init; }
        public Guid RevisionId { get; init; }
        public int PublishedEdition { get; init; }
        public int PublishedUpdate { get; init; }
        public int Edition { get; init; }
        public int Update { get; init; }
        public byte[] WorkflowVersion { get; init; } = [];
        public DateTimeOffset SourceThroughUtc { get; init; }
        public Guid? ExchangeSetId { get; init; }

        public EncMemberPlan Plan() => new(PackageId, SourceDatasetName, DatasetName, Specification, RevisionId,
            PublishedEdition, PublishedUpdate, Edition, Update, Convert.ToBase64String(WorkflowVersion), SourceThroughUtc, ExchangeSetId);
    }
}
