using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Scheduling;

namespace ProductCatalogueAPI.Services.BathymetricSurfaces;

/// <summary>Persists bathymetric scan progress, external producer work and candidate artifacts through the shared queue.</summary>
public sealed class ScheduledBathymetricWorkflow(ScheduledJobRepository jobs, BathymetricSurfaceService surfaces, IS128Catalogue catalogue, IHostEnvironment? environment = null, IBathymetricValidationVerifier? validation = null)
{
    private const ScheduledJobType ScanType = ScheduledJobType.DetectBathymetricSurfaceChanges;
    private const ScheduledJobType ExportType = ScheduledJobType.ExportBathymetricSurface;
    internal const string Checkpoint = nameof(ScheduledJobType.DetectBathymetricSurfaceChanges);
    internal const string PendingPrefix = Checkpoint + "/";

    /// <summary>Fixes the upper bound to the recurrence tick, including on retries.</summary>
    internal Task<BathymetricScanPlan?> PlanScanAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<BathymetricScanPlan>(id, lease, sid, ScanType, async (db, tx, payload) => {
            if (payload is not null)
                return JsonSerializer.Deserialize<BathymetricScanPlan>(payload);
            var through = await db.QuerySingleAsync<DateTimeOffset>(new CommandDefinition("""
                SELECT scan_through_utc FROM dbo.Job WHERE job_id = @Id;
                """, new { Id = id }, tx, cancellationToken: token));
            var previous = await ScheduledEncWorkflow.CheckpointAsync(db, tx, Checkpoint, token);
            if (previous >= through.UtcDateTime)
                return null;
            var plan = new BathymetricScanPlan(previous is DateTime after ? new DateTimeOffset(after) : null, through);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Job SET payload = @Payload WHERE job_id = @Id;
                """, new { Id = id, Payload = JsonSerializer.Serialize(plan) }, tx, cancellationToken: token));
            return plan;
        }, token);

    /// <summary>Queues all changed S-102 datasets and advances the watermark in the receipt transaction.</summary>
    internal Task<JobReceipt?> AcceptScanAsync(Guid id, JobLease lease, string sid, string[] datasets, CancellationToken token) {
        if (datasets.Length > 10_000 || !datasets.All(BathymetricSurfaceService.IsDatasetName))
            return Task.FromResult<JobReceipt?>(null);
        return jobs.CompleteWorkflowAsync(id, lease, sid, ScanType, async (db, tx, payload) => {
            if (payload is null || JsonSerializer.Deserialize<BathymetricScanPlan>(payload) is not { } plan || !catalogue.IsAvailable)
                return false;
            var previous = await ScheduledEncWorkflow.CheckpointAsync(db, tx, Checkpoint, token);
            if (previous != plan.AfterUtc?.UtcDateTime || plan.AfterUtc is null && datasets.Length != 0)
                return false;

            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dataset in datasets) {
                if (surfaces.ResolveDataset(dataset) is not { } product)
                    return false;
                names.Add(product.DatasetName);
            }
            foreach (var name in names)
                await ScheduledEncWorkflow.SetCheckpointAsync(db, tx, PendingPrefix + name, plan.ThroughUtc.UtcDateTime, token);

            // Keep each blocked or busy dataset's observation independently of the global scan watermark.
            var pending = await db.QueryAsync<string>(new CommandDefinition("""
                SELECT SUBSTRING(job_name, LEN(@Prefix) + 1, 64) FROM dbo.JobRunState
                WHERE job_name LIKE @Prefix + '%' ORDER BY job_name;
                """, new { Prefix = PendingPrefix }, tx, cancellationToken: token));
            foreach (var name in pending) {
                if (await ScheduledJobRepository.FindActiveWorkflowAsync(db, tx, ExportType, name, token) is not null ||
                    surfaces.ResolveDataset(name) is not { HasPublishedVersion: true } target ||
                    !await ReadWritableTrackAsync(db, tx, name, target.PublishedEdition, token))
                    continue;

                var pendingThrough = await ScheduledEncWorkflow.CheckpointAsync(db, tx, PendingPrefix + name, token);
                if (pendingThrough is not DateTime observation || await HasAttemptedObservationAsync(db, tx, name, observation, token))
                    continue; // An unchanged failed observation needs an explicit operator retry, not an endless detector loop.
                var track = await ProductRepository.GetOrCreateTrackAsync(db, tx, name, ProductSpecification.S102,
                    ExportEngineKind.Hdf5, target.PublishedEdition, 0, token);
                if (track.State != ProductState.ChangesDetected) {
                    if (!ProductRepository.CanMarkChangesDetected(track))
                        continue;
                    if (await ProductRepository.MarkChangesDetectedAsync(db, tx, [track.Id], "Bathymetric detector", token) != 1)
                        continue;
                }
                if (await ReadDetectedWorkAsync(db, tx, name, target.PublishedEdition, token) is { } work)
                    await jobs.EnqueueWorkflowAsync(db, tx, ExportType, name, work, token);
            }
            await ScheduledEncWorkflow.SetCheckpointAsync(db, tx, Checkpoint, plan.ThroughUtc.UtcDateTime, token);
            return true;
        }, token, ScheduledJobRepository.HashWorkflowResult(datasets));
    }

    /// <summary>Queues an observed producer job, or a Development test job without a detector observation.</summary>
    /// <param name="name">Canonical S-102 dataset name.</param>
    /// <param name="manual">Whether to use the Development-only test override.</param>
    /// <param name="token">Cancels admission before it commits.</param>
    /// <returns>The job ID or null when the workflow cannot accept the request.</returns>
    internal Task<Guid?> QueueExportAsync(string name, bool manual, CancellationToken token) =>
        jobs.QueueExportAsync<ExportWork>(ExportType, name, manual, token, async (db, tx) => {
            if (!catalogue.IsAvailable || surfaces.ResolveDataset(name) is not { HasPublishedVersion: true } product)
                return null;
            if (!manual) {
                // The normal, authorized export command also recovers a failed observation or starts an explicitly selected new dataset.
                if (!await ReadWritableTrackAsync(db, tx, name, product.PublishedEdition, token))
                    return null;
                var through = await ScheduledEncWorkflow.CheckpointAsync(db, tx, PendingPrefix + name, token);
                if (through is null) {
                    if (product.PublishedEdition != 0 || await ScheduledEncWorkflow.CheckpointAsync(db, tx, Checkpoint, token) is not DateTime baseline)
                        return null;
                    through = baseline;
                    await ScheduledEncWorkflow.SetCheckpointAsync(db, tx, PendingPrefix + name, baseline, token);
                }
                var track = await ProductRepository.GetOrCreateTrackAsync(db, tx, name, ProductSpecification.S102,
                    ExportEngineKind.Hdf5, product.PublishedEdition, 0, token);
                if (track.State != ProductState.ChangesDetected && (!ProductRepository.CanMarkChangesDetected(track) ||
                    await ProductRepository.MarkChangesDetectedAsync(db, tx, [track.Id], "Bathymetric export request", token) != 1))
                    return null;
                return await ReadDetectedWorkAsync(db, tx, name, product.PublishedEdition, token);
            }
            return environment?.IsDevelopment() == true && await ReadWritableTrackAsync(db, tx, name, product.PublishedEdition, token, manual: true)
                ? new(name, TimeProvider.System.GetUtcNow(), Manual: true) : null;
        });

    /// <summary>Prevents automatic requeue of an observation that already received an execution budget.</summary>
    private static Task<bool> HasAttemptedObservationAsync(SqlConnection db, SqlTransaction tx, string name, DateTime through, CancellationToken token) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.Job WITH (UPDLOCK, HOLDLOCK)
                WHERE job_type = @Type AND work_key = @Name AND finished_at_utc IS NOT NULL
                  AND COALESCE(JSON_VALUE(payload, '$.Manual'), 'false') = 'false'
                  AND TRY_CONVERT(datetimeoffset(7), JSON_VALUE(payload, '$.ThroughUtc')) >= @Through)
                THEN 1 ELSE 0 END);
            """, new { Type = ExportType, Name = name, Through = new DateTimeOffset(through) }, tx, cancellationToken: token));

    /// <summary>Admits work only when both the persisted observation and the workflow state are present.</summary>
    private static async Task<ExportWork?> ReadDetectedWorkAsync(SqlConnection db, SqlTransaction tx, string name, int publishedEdition, CancellationToken token) {
        var detected = await ScheduledEncWorkflow.CheckpointAsync(db, tx, PendingPrefix + name, token);
        return detected is DateTime through && await ReadWritableTrackAsync(db, tx, name, publishedEdition, token, requireDetected: true)
            ? new(name, new DateTimeOffset(through)) : null;
    }

    /// <summary>Revalidates the admission mode and exact observation window while the producer owns the lease.</summary>
    private async Task<bool> IsExportCurrentAsync(SqlConnection db, SqlTransaction tx, ExportWork work, int publishedEdition, CancellationToken token) =>
        work.Manual ? environment?.IsDevelopment() == true &&
            await ReadWritableTrackAsync(db, tx, work.DatasetName, publishedEdition, token, manual: true)
        : await ReadDetectedWorkAsync(db, tx, work.DatasetName, publishedEdition, token) is { } observed &&
            observed.ThroughUtc >= work.ThroughUtc;

    /// <summary>Reserves one immutable candidate version for an authenticated producer.</summary>
    internal Task<BathymetricExportPlan?> GetExportPlanAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<BathymetricExportPlan>(id, lease, sid, ExportType, async (db, tx, payload) => {
            if (payload is null || JsonSerializer.Deserialize<ExportWork>(payload) is not { } work ||
                !catalogue.IsAvailable || surfaces.ResolveDataset(work.DatasetName) is not { HasPublishedVersion: true } product ||
                product.PublishedEdition is < 0 or int.MaxValue)
                return null;
            var available = await IsExportCurrentAsync(db, tx, work, product.PublishedEdition, token);
            if (!available || await catalogue.ReadFreshElectronicProductVersionAsync(work.DatasetName, "S102", token) is not { } fresh ||
                fresh.Edition != product.PublishedEdition || fresh.Update != 0)
                return null;
            if (work.Plan is { } reserved)
                return reserved.PublishedEdition == product.PublishedEdition ? reserved : null;

            // An externally delivered edition may still exist at the intake after rejection.
            var shipped = await db.ExecuteScalarAsync<int?>(new CommandDefinition("""
                SELECT MAX(r.edition_number)
                FROM dbo.Product p JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id
                JOIN dbo.ProductRevision r ON r.product_export_track_id = t.product_export_track_id
                JOIN dbo.ProductDelivery d ON d.product_revision_id = r.product_revision_id
                JOIN dbo.Job delivery ON delivery.job_id = d.job_id
                WHERE p.dataset_name = @Name AND t.product_specification = 'S102'
                  AND d.status IN ('Delivered', 'Accepted', 'Rejected') AND JSON_VALUE(delivery.payload, '$.Mode') = '2';
                """, new { Name = work.DatasetName }, tx, cancellationToken: token));
            var previous = Math.Max(product.PublishedEdition, shipped ?? 0);
            if (previous == int.MaxValue)
                return null;
            var plan = new BathymetricExportPlan(work.DatasetName, product.PublishedEdition, previous + 1, work.ThroughUtc);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Job SET payload = @Payload WHERE job_id = @Id;
                """, new { Id = id, Payload = JsonSerializer.Serialize(work with { Plan = plan }) }, tx, cancellationToken: token));
            return plan;
        }, token);

    /// <summary>Verifies the producer ZIP and records its exact validation outcome and artifacts under the active lease.</summary>
    internal async Task<JobReceipt?> CompleteExportAsync(Guid id, JobLease lease, string sid, bool passed, IFormFileCollection files, CancellationToken token) {
        if (files.Count > 2 || files.GroupBy(file => file.Name).Any(group => group.Count() > 1) ||
            files.Any(file => file.Name is not ("exchangeSet" or "validationReport")) ||
            passed != (files.GetFile("exchangeSet") is not null) || passed && files.GetFile("validationReport") is null)
            throw new InvalidDataException("A passing export requires one exchange set and one technical validation report.");

        var exchange = await ReadArtifactAsync(files.GetFile("exchangeSet"), ".zip", 256L * 1024 * 1024, ProductArtifactKind.ExchangeSet, token);
        var report = await ReadArtifactAsync(files.GetFile("validationReport"), ".vld", 32L * 1024 * 1024, ProductArtifactKind.ValidationReport, token);
        var resultHash = ScheduledJobRepository.HashWorkflowResult(new { Passed = passed, Exchange = exchange?.Identity, Report = report?.Identity });
        return await jobs.CompleteWorkflowAsync(id, lease, sid, ExportType, async (db, tx, payload) => {
            if (payload is null || JsonSerializer.Deserialize<ExportWork>(payload) is not { Plan: { } plan } work ||
                !catalogue.IsAvailable || surfaces.ResolveDataset(plan.DatasetName) is not { HasPublishedVersion: true } product ||
                product.PublishedEdition != plan.PublishedEdition ||
                !await IsExportCurrentAsync(db, tx, work, plan.PublishedEdition, token) ||
                await catalogue.ReadFreshElectronicProductVersionAsync(plan.DatasetName, "S102", token) is not { } fresh ||
                fresh.Edition != plan.PublishedEdition || fresh.Update != 0)
                return false;
            BathymetricValidatedEvidence? evidence = null;
            if (exchange is not null) {
                using var input = new MemoryStream(exchange.Bytes, writable: false);
                using var zip = new ZipArchive(input, ZipArchiveMode.Read);
                if (await BathymetricExchangeSet.ReadEditionAsync(zip, plan.DatasetName, token) != plan.Edition)
                    return false;
                if (validation is null)
                    throw new BathymetricValidationUnavailableException();
                var metadata = await validation.VerifyAsync(plan, exchange.Bytes, report!.Bytes, token);
                if (metadata is null || metadata.IssueDate == default)
                    throw new InvalidDataException("S-102 technical validation or registration metadata could not be verified.");
                evidence = new(metadata, Convert.ToHexString(exchange.Identity.Hash), Convert.ToHexString(report.Identity.Hash));
            }
            await StoreCandidateAsync(db, tx, id, plan, passed, exchange, report, token);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Job SET payload = @Payload WHERE job_id = @Id;
                """, new { Id = id, Payload = JsonSerializer.Serialize(work with { Registration = evidence }) }, tx, cancellationToken: token));
            // A detector observation belongs to the entire production cycle. Only successful registration consumes it;
            // failure, rejection, discard or a lost receipt must leave the source cutoff recoverable.
            return true;
        }, token, resultHash);
    }

    /// <summary>Preserves operator holds and prevents exports from replacing a delivery or unapplied acceptance.</summary>
    private static async Task<bool> ReadWritableTrackAsync(SqlConnection db, SqlTransaction tx, string name, int publishedEdition, CancellationToken token, bool requireDetected = false, bool manual = false) =>
        await db.ExecuteScalarAsync<bool>(new CommandDefinition($$"""
            SELECT CONVERT(bit, CASE WHEN (@RequireDetected = 0 OR EXISTS (
                SELECT 1 FROM dbo.Product p WITH (UPDLOCK, HOLDLOCK)
                JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
                    ON t.product_id = p.product_id AND t.product_specification = 'S102'
                WHERE p.dataset_name = @Name AND t.state = @Pending
            )) AND NOT EXISTS (
                SELECT 1 FROM dbo.Product p WITH (UPDLOCK, HOLDLOCK)
                JOIN dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
                    ON t.product_id = p.product_id AND t.product_specification = 'S102'
                LEFT JOIN dbo.ProductExportTrackFreezeHold h ON h.product_export_track_id = t.product_export_track_id
                WHERE p.dataset_name = @Name
                  AND ({{ProductRepository.ActiveWorkPredicate(locked: true, jobFilter: "j.job_type <> 11")}}
                       OR h.product_export_track_id IS NOT NULL OR t.state IN @Protected OR (@Manual = 1 AND t.state = @Pending)
                       OR t.published_edition <> @PublishedEdition OR t.published_update <> 0))
                THEN 1 ELSE 0 END);
            """, new { Name = name, PublishedEdition = publishedEdition, RequireDetected = requireDetected, Manual = manual,
                Pending = ProductState.ChangesDetected, Protected = new[] { (int)ProductState.Frozen, (int)ProductState.Exporting,
                    (int)ProductState.Validating, (int)ProductState.InTransit, (int)ProductState.AcceptedForDistribution,
                    (int)ProductState.ReadyForDistribution, (int)ProductState.Rejected } }, tx, cancellationToken: token));

    /// <summary>Commits the candidate, its status history and exact artifacts in the receipt transaction.</summary>
    private static async Task StoreCandidateAsync(SqlConnection db, SqlTransaction tx, Guid id, BathymetricExportPlan plan,
        bool passed, OutputArtifact? exchange, OutputArtifact? report, CancellationToken token) {
        var track = await db.QuerySingleAsync<Guid>(new CommandDefinition("""
            DECLARE @Now datetime2(7) = SYSUTCDATETIME();
            DECLARE @Product uniqueidentifier = (SELECT product_id FROM dbo.Product WITH (UPDLOCK, HOLDLOCK) WHERE dataset_name = @DatasetName);
            IF @Product IS NULL BEGIN
                SET @Product = NEWID();
                INSERT dbo.Product(product_id, dataset_name, created_at_utc) VALUES (@Product, @DatasetName, @Now);
            END;
            DECLARE @Track uniqueidentifier = (SELECT product_export_track_id FROM dbo.ProductExportTrack WITH (UPDLOCK, HOLDLOCK)
                WHERE product_id = @Product AND product_specification = 'S102');
            IF @Track IS NULL BEGIN
                SET @Track = NEWID();
                INSERT dbo.ProductExportTrack(product_export_track_id, product_id, product_specification, export_engine,
                    state, published_edition, published_update, candidate_edition, candidate_update, updated_at_utc)
                VALUES (@Track, @Product, 'S102', 'Hdf5', @State, @PublishedEdition, 0, @Edition, 0, @Now);
            END ELSE BEGIN
                UPDATE dbo.ProductExportTrack SET state = @State, published_edition = @PublishedEdition, published_update = 0,
                    candidate_edition = @Edition, candidate_update = 0, candidate_previous_state = @Idle, updated_at_utc = @Now
                WHERE product_export_track_id = @Track;
            END;
            INSERT dbo.ProductRevision(product_revision_id, product_export_track_id, revision_type, edition_number, update_number,
                dataset_yaml, created_by, created_at_utc)
            VALUES (@Id, @Track, 'NewEdition', @Edition, 0, '', 'Bathymetric producer', @Now);
            UPDATE dbo.Job SET revision_id = @Id WHERE job_id = @Id;
            INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number,
                owner, occurred_at_utc, error_code, error_message)
            VALUES (NEWID(), @Track, @State, @Edition, 0, 'Bathymetric producer', @Now, @ErrorCode, @ErrorMessage);
            SELECT @Track;
            """, new { Id = id, plan.DatasetName, plan.PublishedEdition, plan.Edition, Idle = ProductState.Idle,
                State = passed ? ProductState.ReadyForDistribution : ProductState.Error,
                ErrorCode = passed ? null : "BATHYMETRIC_VALIDATION_FAILED",
                ErrorMessage = passed ? null : "The bathymetric producer reported a failed export or validation." }, tx, cancellationToken: token));

        foreach (var artifact in new[] { exchange, report }.OfType<OutputArtifact>()) {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT dbo.ProductArtifact(product_artifact_id, product_export_track_id, product_revision_id, artifact_kind,
                    file_name, media_type, content, sha256, created_at_utc)
                VALUES (NEWID(), @Track, @Id, @Kind, @Name, @ContentType, @Bytes, @Hash, SYSUTCDATETIME());
                """, new { Track = track, Id = id, Kind = artifact.Kind.ToString(), artifact.Identity.Name,
                    ContentType = artifact.Kind == ProductArtifactKind.ExchangeSet ? "application/zip" : "application/octet-stream",
                    artifact.Bytes, artifact.Identity.Hash }, tx, cancellationToken: token));
        }
    }

    /// <summary>Reads a bounded producer artifact and derives the identity used to compare receipt replays.</summary>
    private static async Task<OutputArtifact?> ReadArtifactAsync(IFormFile? file, string extension, long limit, ProductArtifactKind kind, CancellationToken token) {
        if (file is null)
            return null;
        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (file.Length <= 0 || file.Length > limit || name.Length > 255 || name.Any(char.IsControl) ||
            !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid bathymetric output filename or size.");
        await using var stream = file.OpenReadStream();
        var content = new byte[checked((int)file.Length)];
        await stream.ReadExactlyAsync(content, token);
        return new(kind, new(name, SHA256.HashData(content)), content);
    }

    internal sealed record ExportWork(string DatasetName, DateTimeOffset ThroughUtc, BathymetricExportPlan? Plan = null, bool Manual = false,
        BathymetricValidatedEvidence? Registration = null);
    private sealed record ArtifactIdentity(string Name, byte[] Hash);
    private sealed record OutputArtifact(ProductArtifactKind Kind, ArtifactIdentity Identity, byte[] Bytes);
}
