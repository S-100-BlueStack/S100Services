using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Services.Detection;

/// <summary>Decides which source observations warrant a versioned ENC reservation. All source reads run in Scheduler.</summary>
public sealed class ScheduledEncWorkflow(ScheduledJobRepository jobs, IS128Catalogue products, IConfiguration configuration, TimeProvider clock, DbConnectionFactory connections, IHostEnvironment? environment = null)
{
    internal const string Checkpoint = nameof(ScheduledJobType.DetectENCChanges);
    private IS128Catalogue Catalogue => products;

    /// <summary>Marks an eligible ENC source and its mapped member before the detector submits its export evidence.</summary>
    /// <param name="datasetNames">Distinct datasets selected by the detector.</param>
    /// <param name="specification">Specification of the names in this batch.</param>
    /// <param name="owner">Authenticated actor recorded in history.</param>
    /// <param name="token">Cancels state persistence before commit.</param>
    /// <returns>Whether the eligible member states were committed.</returns>
    internal async Task<bool> MarkChangesDetectedAsync(string[] datasetNames, ProductSpecification specification, string owner, CancellationToken token) {
        if (datasetNames.Length == 0)
            return true;
        await using var db = (SqlConnection)connections.Create();
        await db.OpenAsync(token);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(token);
        var through = clock.GetUtcNow().UtcDateTime;
        var sources = new SortedDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in datasetNames) {
            var identity = ExportProductResolver.Resolve(Catalogue, name, specification);
            if (identity is not null && ExportProductResolver.ResolveEncSource(Catalogue, identity) is { } source)
                sources.TryAdd(source, specification == ProductSpecification.S57 ? identity.DatasetName : null);
        }

        foreach (var (source, requestedS57) in sources) {
            if (await ScheduledJobRepository.FindActiveWorkflowAsync(db, tx, ScheduledJobType.ExportDataset, source, token) is not null)
                continue;
            var work = await PrepareAsync(db, tx, source, through, through, [], [], manual: false, token, requireEvidence: false);
            if (work is null || !MatchesRequest(work, requestedS57) || work.TracksToMark.Length == 0)
                continue;
            if (await ProductRepository.MarkChangesDetectedAsync(db, tx, work.TracksToMark, owner, token) != work.TracksToMark.Length)
                return false;
        }
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    /// <summary>Queues an observed source snapshot, or a Development test snapshot without detector evidence.</summary>
    /// <param name="name">Canonical S-101 source dataset name.</param>
    /// <param name="requestedS57">Exact mapped S-57 member requested, when applicable.</param>
    /// <param name="manual">Whether the Development-only test override was requested.</param>
    /// <param name="token">Cancels admission before commit.</param>
    /// <returns>The admitted job ID, or null when no eligible work exists.</returns>
    internal Task<Guid?> QueueExportAsync(string name, string? requestedS57, bool manual, CancellationToken token) =>
        jobs.QueueExportAsync<SnapshotWork>(ScheduledJobType.ExportDataset, name, manual, token, async (db, tx) => {
            if (!manual) {
                var detected = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
                    SELECT CASE WHEN recent.state IN (0, 1, 3, 4) THEN recent.payload END
                    FROM (SELECT TOP (1) j.state, j.payload
                        FROM dbo.Job j WHERE j.work_key = @Name AND j.job_type = @Type
                          AND JSON_VALUE(j.payload, '$.Manual') = 'false'
                        ORDER BY j.created_at_utc DESC, j.job_id DESC) recent;
                    """, new { Name = name, Type = ScheduledJobType.ExportDataset }, tx, cancellationToken: token));
                var queued = detected is null ? null : JsonSerializer.Deserialize<SnapshotWork>(detected);
                return queued is not null && MatchesRequest(queued, requestedS57) && await IsReservedAsync(db, tx, queued, token) ? queued : null;
            }
            if (environment?.IsDevelopment() != true)
                return null;

            var through = clock.GetUtcNow().UtcDateTime;
            var baseline = DpcArchiveBaseline.ReadConfigured(configuration, through);
            var stored = await CheckpointAsync(db, tx, Checkpoint, token);
            var replay = await ReadReplayAsync(db, tx, name, token);
            var effectiveBaseline = DpcArchiveBaseline.Resolve(baseline, await CheckpointAsync(db, tx, DpcArchiveBaseline.StateKey, token));
            var after = replay ?? stored ?? effectiveBaseline ?? EncChangeSummary.GetCopenhagenDayStartUtc(through);
            after = DpcArchiveBaseline.Clamp(after, effectiveBaseline);
            var work = await PrepareAsync(db, tx, name, after, through, [], [], true, token);
            // A new catalogue generation may replace a mapping after the HTTP route resolved it.
            return work is not null && MatchesRequest(work, requestedS57) ? work : null;
        });

    /// <summary>Rejects admission if the selected S-57 member changed during catalogue resolution.</summary>
    private static bool MatchesRequest(SnapshotWork work, string? requestedS57) =>
        requestedS57 is null || string.Equals(work.Mapped, requestedS57, StringComparison.OrdinalIgnoreCase);

    internal async Task<EncScanPlan?> PlanScanAsync(Guid id, JobLease lease, string sid, CancellationToken token) {
        var status = await jobs.GetAsync(id, token);
        if (status is null)
            return null;
        return await jobs.UseWorkflowAsync<EncScanPlan>(id, lease, sid, ScheduledJobType.DetectENCChanges, async (db, tx, payload) => {
            if (payload is not null)
                return JsonSerializer.Deserialize<EncScanPlan>(payload);

            var through = status.CreatedAtUtc.UtcDateTime;
            var baseline = DpcArchiveBaseline.Resolve(DpcArchiveBaseline.ReadConfigured(configuration, clock.GetUtcNow().UtcDateTime),
                await CheckpointAsync(db, tx, DpcArchiveBaseline.StateKey, token));
            if (baseline > through)
                return null;
            if (baseline.HasValue) {
                var old = await db.QueryAsync<Guid>(new CommandDefinition("""
                    SELECT package_id FROM dbo.EncPackage WITH (UPDLOCK, HOLDLOCK) WHERE scan_from_utc < @Baseline;
                    """, new { Baseline = baseline.Value }, tx, cancellationToken: token));
                foreach (var packageId in old) {
                    var discarded = await EncPackageRepository.DiscardScheduledAsync(db, tx, packageId, "import baseline",
                        through, preserveScanBound: true, token);
                    if (discarded.Status != EncPackageDiscardStatus.Discarded)
                        return null;
                }
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.JobRunState SET scan_from_utc = @Baseline WHERE scan_from_utc < @Baseline;
                    """, new { Baseline = baseline.Value }, tx, cancellationToken: token));
                if (await CheckpointAsync(db, tx, DpcArchiveBaseline.StateKey, token) != baseline)
                    await SetCheckpointAsync(db, tx, DpcArchiveBaseline.StateKey, baseline.Value, token);
            }

            var after = DpcArchiveBaseline.Clamp(await CheckpointAsync(db, tx, Checkpoint, token)
                ?? baseline ?? EncChangeSummary.GetCopenhagenDayStartUtc(through), baseline);
            var replay = await db.QueryAsync<EncSourceWindow>(new CommandDefinition("""
                SELECT COALESCE(r.source_dataset_name, p.source_dataset_name) AS DatasetName,
                    COALESCE(p.scan_from_utc, r.scan_from_utc) AS AfterUtc, p.detected_at_utc AS SnapshotUtc
                FROM (SELECT * FROM dbo.JobRunState WHERE source_dataset_name IS NOT NULL) r FULL JOIN dbo.EncPackage p ON p.source_dataset_name = r.source_dataset_name;
                """, transaction: tx, cancellationToken: token));
            var blocked = await ReadBlockedSourcesAsync(db, tx, token);
            var plan = new EncScanPlan(after, through, replay.Select(w => w with {
                AfterUtc = DpcArchiveBaseline.Clamp(Utc(w.AfterUtc), baseline),
                SnapshotUtc = w.SnapshotUtc.HasValue ? Utc(w.SnapshotUtc.Value) : null
            }).Where(w => w.AfterUtc < through).ToArray()) { BlockedDatasetNames = blocked };
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Job SET payload = @Payload WHERE job_id = @Id;
                """, new { Id = id, Payload = JsonSerializer.Serialize(plan) }, tx, cancellationToken: token));
            return plan;
        }, token);
    }

    /// <summary>Reads currently blocked ENC sources so Scheduler can omit them from state updates while keeping their observations.</summary>
    /// <param name="db">System database connection.</param>
    /// <param name="tx">Scan-plan transaction.</param>
    /// <param name="token">Cancels state and catalogue reads.</param>
    /// <returns>Canonical S-101 names whose state should be left untouched by this scan.</returns>
    private async Task<string[]> ReadBlockedSourcesAsync(SqlConnection db, SqlTransaction tx, CancellationToken token) {
        var blocked = await db.QueryAsync<(string Name, string Specification)>(new CommandDefinition("""
            SELECT source_dataset_name, 'S101' FROM dbo.EncPackage WHERE is_paused = 1
            UNION
            SELECT p.dataset_name, t.product_specification
            FROM dbo.ProductExportTrack t
            INNER JOIN dbo.Product p ON p.product_id = t.product_id
            LEFT JOIN dbo.ProductExportTrackFreezeHold h ON h.product_export_track_id = t.product_export_track_id
            WHERE t.product_specification IN ('S101', 'S57')
              AND (t.state = @InTransit OR h.product_export_track_id IS NOT NULL);
            """, new { InTransit = (int)ProductState.InTransit }, tx, cancellationToken: token));
        return blocked.Select(row => row.Specification == "S101" ? row.Name
                : ExportProductResolver.ResolveEncSource(Catalogue, new(row.Name, ProductSpecification.S57)))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Commits scan observations and queues exports for tracks already marked ChangesDetected.</summary>
    /// <param name="id">Prepared ENC detector job.</param>
    /// <param name="sid">Authenticated detector identity.</param>
    /// <param name="result">Exact lease and source observations.</param>
    /// <param name="token">Cancels admission before commit.</param>
    /// <returns>The committed receipt, or null when the scan or its evidence is invalid.</returns>
    internal Task<JobReceipt?> AcceptScanAsync(Guid id, string sid, EncScanResult result, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, result.Lease, sid, ScheduledJobType.DetectENCChanges, async (db, tx, payload) => {
            var plan = payload is null ? null : JsonSerializer.Deserialize<EncScanPlan>(payload);
            if (plan is null || result.Sources is not { Length: <= 10_000 } ||
                result.Sources.Any(s => s is null || !ValidSource(s, plan)) ||
                result.Sources.Select(s => s.DatasetName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Sources.Length ||
                await CheckpointAsync(db, tx, Checkpoint, token) >= plan.ThroughUtc)
                return false;
            var activeWindows = plan.Replay.ToDictionary(w => w.DatasetName, StringComparer.OrdinalIgnoreCase);
            foreach (var source in result.Sources.OrderBy(s => s.DatasetName, StringComparer.OrdinalIgnoreCase)) {
                var existing = activeWindows.GetValueOrDefault(source.DatasetName)?.SnapshotUtc;
                if (existing.HasValue ? source.SinceSnapshot.Length == 0 : source.Changes.Length == 0)
                    continue;
                await EncPackageRepository.UpsertReplayAsync(db, tx, source.DatasetName, source.AfterUtc, token);
                var newest = source.Changes.Concat(source.SinceSnapshot).Max(c => c.EditedAtUtc);
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.JobRunState SET observed_through_utc = CONVERT(datetime2(7), @ObservedUtc, 127)
                    WHERE source_dataset_name = @Source AND (observed_through_utc IS NULL OR observed_through_utc < CONVERT(datetime2(7), @ObservedUtc, 127));
                    """, new { Source = source.DatasetName, ObservedUtc = newest.ToString("O", System.Globalization.CultureInfo.InvariantCulture) },
                    tx, cancellationToken: token));
                if (await ScheduledJobRepository.FindActiveWorkflowAsync(db, tx, ScheduledJobType.ExportDataset, source.DatasetName, token) is not null)
                    continue;
                var work = await PrepareAsync(db, tx, source.DatasetName, source.AfterUtc, plan.ThroughUtc,
                    source.Changes, source.SinceSnapshot, false, token, requirePending: true);
                if (work is null)
                    continue;
                await jobs.EnqueueWorkflowAsync(db, tx, ScheduledJobType.ExportDataset, work.Source, work, token);
            }
            await SetCheckpointAsync(db, tx, Checkpoint, plan.ThroughUtc, token);
            return true;
        }, token, ScheduledJobRepository.HashWorkflowResult(result));

    internal Task<EncSnapshotPlan?> ReadSnapshotAsync(Guid id, JobLease lease, string sid, CancellationToken token) =>
        jobs.UseWorkflowAsync<EncSnapshotPlan>(id, lease, sid, ScheduledJobType.ExportDataset, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<SnapshotWork>(payload);
            if (work is null || !await IsReservedAsync(db, tx, work, token))
                return null;

            return new(work.Source, work.Edition101, work.Published101 == 0,
                work.Changes.Concat(work.SinceSnapshot).Where(c => c.CurrentInProduct && !c.Deleted)
                    .Select(c => c.FeatureId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                null, work.ThroughUtc) {
                PriorPublishedEdition = work.PreviousPackage is null && work.Published101 > 0 ? work.Published101 : null,
                PriorMembershipCandidates = work.Changes.Concat(work.SinceSnapshot).Select(c => c.FeatureId)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                PriorExplicitRemovals = work.Changes.Concat(work.SinceSnapshot).Where(c => c.Deleted || !c.CurrentInProduct)
                    .Select(c => c.FeatureId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            };
        }, token);

    internal Task<JobReceipt?> AcceptSnapshotAsync(Guid id, string sid, EncSnapshotResult result, CancellationToken token) =>
        jobs.CompleteWorkflowAsync(id, result.Lease, sid, ScheduledJobType.ExportDataset, async (db, tx, payload) => {
            var work = payload is null ? null : JsonSerializer.Deserialize<SnapshotWork>(payload);
            if (work is null || string.IsNullOrWhiteSpace(result.Yaml) || result.IncludedFeatures is not { Length: <= 200_000 } ||
                result.IncludedFeatures.Any(id => !Guid.TryParse(id, out _)) ||
                result.ManualChanges is not { Length: 0 } ||
                !EncSnapshotMembership.MatchesCell(result.Yaml, work.Source) || !await IsReservedAsync(db, tx, work, token))
                return false;

            var previous = await ReadPackageAsync(db, tx, work.Source, token);
            if (previous?.Id != work.PreviousPackage)
                return false;

            var included = result.IncludedFeatures.ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Only observations already reported by DPC may contribute to an export change summary.
            var observed = work.Changes;
            var removed = observed.Concat(work.SinceSnapshot).Where(c => c.Deleted || !c.CurrentInProduct || !included.Contains(c.FeatureId))
                .Select(c => c.FeatureId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var prior = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (removed.Length > 0) {
                if (previous is not null) {
                    prior.UnionWith(EncSnapshotMembership.FindSourceMembers(previous.DatasetYaml, removed));
                    prior.UnionWith(EncSnapshotMembership.ReadSummaryFeatureIds(previous.SummaryYaml));
                }
                else if (work.Published101 > 0) {
                    var requested = removed.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (result.PriorPublishedMembers is not { } members || members.Length > requested.Count ||
                        members.Any(member => !requested.Contains(member)))
                        return false;
                    prior.UnionWith(members);
                }
            }
            bool Relevant(EncFeatureChange change) => change.CurrentInProduct && !change.Deleted && included.Contains(change.FeatureId)
                || prior.Contains(change.FeatureId);
            var changes = observed.Where(Relevant)
                .SelectMany(c => c.Paths.Select(path => new ProductChange(c.FeatureId, c.Code, path, c.EditedAtUtc, c.Deleted))).ToArray();
            if (!work.Manual && (previous is null ? changes.Length == 0 : !work.SinceSnapshot.Any(Relevant))) {
                if (!work.Repair.HasValue)
                    await ClearUnconfirmedChangesAsync(db, tx, work, token);
                await RetireReplayAsync(db, tx, work, token);
                return true;
            }

            if (previous is not null && !work.Repair.HasValue && (await EncPackageRepository.DiscardScheduledAsync(db, tx, previous.Id,
                "ENC Scheduler", clock.GetUtcNow().UtcDateTime, preserveScanBound: true, token)).Status != EncPackageDiscardStatus.Discarded)
                return false;

            if (!work.Manual && !work.Repair.HasValue && changes.Length == 0) {
                // A verified cumulative revert retires the superseded candidates.
                await RetireReplayAsync(db, tx, work, token);
                return true;
            }

            var snapshot = new EncPackage {
                Id = work.Repair.HasValue ? previous!.Id : id, SourceDatasetName = work.Source, S57DatasetName = work.Mapped,
                ScanFromUtc = work.AfterUtc, DetectedAtUtc = work.ThroughUtc,
                BuiltAtUtc = clock.GetUtcNow().UtcDateTime, DatasetYaml = result.Yaml,
                SummaryYaml = EncChangeSummary.SerializeManual(work.Source, work.AfterUtc, work.ThroughUtc, changes)
            };
            var reservation = new EncQueueReservation(new(work.Published101, work.Update101, work.Edition101),
                new(work.Published57, work.Update57, work.Edition57), 1);
            if (work.Repair is { } repaired) {
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.EncPackage SET dataset_yaml = @DatasetYaml, summary_yaml = @SummaryYaml,
                        detected_at_utc = CONVERT(datetime2(7), @Cutoff, 127), built_at_utc = @BuiltAtUtc, error_message = NULL
                    WHERE package_id = @Id;
                    """, new { snapshot.Id, snapshot.DatasetYaml, snapshot.SummaryYaml, snapshot.BuiltAtUtc,
                        Cutoff = snapshot.DetectedAtUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture) }, tx, cancellationToken: token));
                if (!await EncPackageRepository.ReserveScheduledPairAsync(db, tx, snapshot, reservation, token, repaired))
                    return false;
            } else if (!await EncPackageRepository.CreateScheduledAsync(db, tx, snapshot, true, token, reservation))
                return false;

            // The complete snapshot covers pending edits up to its reservation cutoff.
            // RetireReplayAsync preserves newer observations and never advances the global DPC checkpoint.
            if (!work.Manual && !work.Repair.HasValue)
                await RetireReplayAsync(db, tx, work, token);
            return true;
        }, token, ScheduledJobRepository.HashWorkflowResult(result));

    private async Task<SnapshotWork?> PrepareAsync(SqlConnection db, SqlTransaction tx, string source, DateTime after, DateTime through,
        EncFeatureChange[] changes, EncFeatureChange[] sinceSnapshot, bool manual, CancellationToken token, bool requirePending = false, bool requireEvidence = true) {
        var (v101, v57) = await Catalogue.ReadMappedEncVersionsAsync(source, token);
        var target = v57?.DatasetName;
        if (v101?.Edition is not int p101 || !v101.Update.HasValue && p101 != 0 ||
            v57 is not null && (!ValidName(target) || !v57.Edition.HasValue || !v57.Update.HasValue && v57.Edition != 0))
            return null;
        var u101 = v101.Update.GetValueOrDefault();
        var p57 = v57?.Edition ?? 0;
        var u57 = v57?.Update ?? 0;

        var previous = await ReadPackageAsync(db, tx, source, token);
        if (previous is not null && (previous.IsPaused || !string.Equals(previous.S57DatasetName, target, StringComparison.OrdinalIgnoreCase) || Utc(previous.DetectedAtUtc) >= through))
            return null;
        var s101 = await ProductRepository.GetOrCreateTrackAsync(db, tx, source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, p101, u101, token);
        var s57 = target is null ? null : await ProductRepository.GetOrCreateTrackAsync(db, tx, target, ProductSpecification.S57, ExportEngineKind.IsoIec8211, p57, u57, token);
        if (s101.PublishedEdition != p101 || s101.PublishedUpdate != u101 || s57 is not null && (s57.PublishedEdition != p57 || s57.PublishedUpdate != u57) ||
            s101.IsManuallyFrozen || s57?.IsManuallyFrozen == true ||
            manual && (s101.State == ProductState.ChangesDetected || s57?.State == ProductState.ChangesDetected))
            return null;
        ProductSpecification? repair = null;
        if (previous is not null) {
            if (s101.State == ProductState.ChangesDetected && s101.CandidateEdition is null && s57 is not null && CanRetain(s57))
                repair = ProductSpecification.S101;
            else if (s57 is not null && s57.State == ProductState.ChangesDetected && s57.CandidateEdition is null && CanRetain(s101))
                repair = ProductSpecification.S57;
        }
        if (!manual && !repair.HasValue && (!CanMarkDetected(s101) || s57 is not null && !CanMarkDetected(s57)))
            return null;
        if (!manual && requirePending &&
            (repair != ProductSpecification.S57 && s101.State != ProductState.ChangesDetected ||
             repair != ProductSpecification.S101 && s57 is not null && s57.State != ProductState.ChangesDetected))
            return null;
        if (previous is not null && repair is null && (await EncPackageRepository.DiscardScheduledAsync(db, tx, previous.Id, "ENC Scheduler",
            through, preserveScanBound: true, token, inspectOnly: true)).Status != EncPackageDiscardStatus.Discarded)
            return null;
        if (previous is null && (s101.CandidateEdition.HasValue || s57?.CandidateEdition.HasValue == true ||
            manual && (s101.State is not (ProductState.Idle or ProductState.ChangesDetected) ||
                s57 is not null && s57.State is not (ProductState.Idle or ProductState.ChangesDetected))))
            return null;

        var acknowledged = await db.ExecuteScalarAsync<DateTime?>(new CommandDefinition("""
            SELECT MAX(occurred_at_utc) FROM dbo.ProductStateHistory WHERE product_export_track_id IN @Ids AND error_code = 'ENC_PACKAGE_ACKNOWLEDGED';
            """, new { Ids = s57 is null ? new[] { s101.Id } : new[] { s101.Id, s57.Id } }, tx, cancellationToken: token));
        if (acknowledged is { } cutoff && cutoff > after) {
            after = Utc(cutoff);
            changes = changes.Where(c => c.EditedAtUtc > cutoff).ToArray();
            sinceSnapshot = sinceSnapshot.Where(c => c.EditedAtUtc > cutoff).ToArray();
        }
        if (after > through || requireEvidence && !manual && changes.Length == 0 && sinceSnapshot.Length == 0)
            return null;
        return new(source, target, previous?.Id, after, through, p101, u101, s101.NextNewEdition,
            p57, u57, s57?.NextNewEdition ?? 0, manual, changes, sinceSnapshot) {
            Repair = repair,
            TracksToMark = new[] { s101, s57 }.OfType<ProductExportTrackRecord>()
                .Where(track => (!repair.HasValue || track.ProductSpecification == repair.Value) && ProductRepository.CanMarkChangesDetected(track))
                .Select(track => track.Id).ToArray()
        };
    }

    /// <summary>Accepts an already pending track or a track eligible for the detector transition.</summary>
    private static bool CanMarkDetected(ProductExportTrackRecord track) =>
        track.State == ProductState.ChangesDetected || ProductRepository.CanMarkChangesDetected(track);

    /// <summary>Restores the prior state and diagnostic when snapshot membership disproves the observed change.</summary>
    private static Task ClearUnconfirmedChangesAsync(SqlConnection db, SqlTransaction tx, SnapshotWork work, CancellationToken token) =>
        db.ExecuteAsync(new CommandDefinition("""
            DECLARE @Changed TABLE (TrackId uniqueidentifier, State int, Edition int, UpdateNumber int, AtUtc datetime2(7),
                ErrorCode nvarchar(64), ErrorMessage nvarchar(1024));
            UPDATE t SET state = COALESCE(prior.state, @Idle), updated_at_utc = SYSUTCDATETIME(),
                candidate_previous_state = CASE WHEN t.candidate_edition IS NULL THEN NULL ELSE t.candidate_previous_state END
            OUTPUT inserted.product_export_track_id, inserted.state, COALESCE(inserted.candidate_edition, inserted.published_edition),
                COALESCE(inserted.candidate_update, inserted.published_update), inserted.updated_at_utc, prior.error_code, prior.error_message
            INTO @Changed
            FROM dbo.ProductExportTrack t JOIN dbo.Product p ON p.product_id = t.product_id
            OUTER APPLY (
                SELECT TOP (1) h.state, h.error_code, h.error_message FROM dbo.ProductStateHistory h
                WHERE h.product_export_track_id = t.product_export_track_id AND h.state <> @Pending
                ORDER BY h.occurred_at_utc DESC, h.product_state_history_id DESC
            ) prior
            WHERE t.state = @Pending AND (@HasSnapshot = 0 OR prior.state IN (@Error, @Ready))
              AND ((p.dataset_name = @Source AND t.product_specification = 'S101')
                OR (p.dataset_name = @Mapped AND t.product_specification = 'S57'));
            INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number,
                owner, occurred_at_utc, error_code, error_message)
            SELECT NEWID(), TrackId, State, Edition, UpdateNumber, 'ENC detector', AtUtc, ErrorCode, ErrorMessage FROM @Changed;
            """, new { work.Source, work.Mapped, HasSnapshot = work.PreviousPackage.HasValue, Pending = ProductState.ChangesDetected,
                Idle = ProductState.Idle, Error = ProductState.Error, Ready = ProductState.ReadyForDistribution }, tx, cancellationToken: token));

    private static bool CanRetain(ProductExportTrackRecord track) =>
        track.CandidateEdition.HasValue && track.State is
            ProductState.ReadyForDistribution or ProductState.InTransit or ProductState.AcceptedForDistribution;

    private async Task<bool> IsReservedAsync(SqlConnection db, SqlTransaction tx, SnapshotWork work, CancellationToken token) {
        if (work.Manual && environment?.IsDevelopment() != true)
            return false;
        if (!work.Manual && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT CONVERT(bit, CASE WHEN EXISTS (
                    SELECT 1 FROM dbo.JobRunState WITH (UPDLOCK, HOLDLOCK)
                    WHERE source_dataset_name = @Source AND observed_through_utc > CONVERT(datetime2(7), @AfterUtc, 127)
                ) THEN 1 ELSE 0 END);
                """, new { work.Source, AfterUtc = work.AfterUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture) },
                tx, cancellationToken: token)))
            return false;
        var current = await PrepareAsync(db, tx, work.Source, work.AfterUtc, work.ThroughUtc, work.Changes, work.SinceSnapshot,
            work.Manual, token, requirePending: !work.Manual);
        return current is not null && current.PreviousPackage == work.PreviousPackage && current.AfterUtc == work.AfterUtc &&
            current.Mapped == work.Mapped && current.Published101 == work.Published101 && current.Update101 == work.Update101 &&
            current.Edition101 == work.Edition101 && current.Published57 == work.Published57 && current.Update57 == work.Update57 &&
            current.Edition57 == work.Edition57 && current.Repair == work.Repair;
    }

    private static Task RetireReplayAsync(SqlConnection db, SqlTransaction tx, SnapshotWork work, CancellationToken token) =>
        db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM dbo.JobRunState WHERE source_dataset_name = @Source
                AND scan_from_utc >= CONVERT(datetime2(7), @AfterUtc, 127)
                AND (observed_through_utc IS NULL OR observed_through_utc <= CONVERT(datetime2(7), @ThroughUtc, 127));
            """, new { work.Source, AfterUtc = work.AfterUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ThroughUtc = work.ThroughUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture) }, tx, cancellationToken: token));

    private static Task<EncPackage?> ReadPackageAsync(SqlConnection db, SqlTransaction tx, string source, CancellationToken token) =>
        db.QuerySingleOrDefaultAsync<EncPackage>(new CommandDefinition("""
            SELECT p.package_id AS Id, p.s57_dataset_name AS S57DatasetName, p.detected_at_utc AS DetectedAtUtc, p.is_paused AS IsPaused,
                p.dataset_yaml AS DatasetYaml, p.summary_yaml AS SummaryYaml
            FROM dbo.EncPackage p WITH (UPDLOCK, HOLDLOCK)
            WHERE p.source_dataset_name = @Source;
            """, new { Source = source }, tx, cancellationToken: token));

    private static async Task<DateTime?> ReadReplayAsync(SqlConnection db, SqlTransaction tx, string source, CancellationToken token) =>
        await db.ExecuteScalarAsync<DateTime?>(new CommandDefinition("""
            SELECT scan_from_utc FROM dbo.JobRunState WHERE source_dataset_name = @Source;
            """, new { Source = source }, tx, cancellationToken: token)) is { } instant ? Utc(instant) : null;

    internal static async Task<DateTime?> CheckpointAsync(SqlConnection db, SqlTransaction tx, string key, CancellationToken token) =>
        await db.ExecuteScalarAsync<DateTime?>(new CommandDefinition("""
            SELECT last_successful_run_utc FROM dbo.JobRunState WITH (UPDLOCK, HOLDLOCK)
            WHERE job_name = @Key;
            """, new { Key = key }, tx, cancellationToken: token)) is { } instant ? Utc(instant) : null;

    internal static Task SetCheckpointAsync(SqlConnection db, SqlTransaction tx, string key, DateTime instant, CancellationToken token) =>
        db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.JobRunState WITH (UPDLOCK, HOLDLOCK)
            SET last_successful_run_utc = CONVERT(datetime2(7), @Instant, 127) WHERE job_name = @Key;
            IF @@ROWCOUNT = 0
                INSERT dbo.JobRunState(job_name, last_successful_run_utc) VALUES (@Key, CONVERT(datetime2(7), @Instant, 127));
            """, new { Key = key, Instant = instant.ToString("O", System.Globalization.CultureInfo.InvariantCulture) }, tx, cancellationToken: token));

    private static bool ValidSource(EncSourceChange source, EncScanPlan plan) {
        var replay = plan.Replay.SingleOrDefault(r => string.Equals(r.DatasetName, source.DatasetName, StringComparison.OrdinalIgnoreCase));
        return ValidName(source.DatasetName) && source.AfterUtc == (replay?.AfterUtc ?? plan.AfterUtc) &&
            ValidChanges(source.Changes, source.AfterUtc, plan.ThroughUtc) &&
            (replay?.SnapshotUtc is { } snapshot
                ? ValidChanges(source.SinceSnapshot, snapshot, plan.ThroughUtc) : source.SinceSnapshot is { Length: 0 });
    }

    private static bool ValidChanges(EncFeatureChange[]? changes, DateTime after, DateTime through) =>
        changes is { Length: <= 100_000 } && changes.All(c => c is not null && Guid.TryParse(c.FeatureId, out _) &&
            c.Code is { Length: > 0 and <= 200 } && c.EditedAtUtc.Kind == DateTimeKind.Utc &&
            c.EditedAtUtc > after && c.EditedAtUtc <= through && c.Paths is { Length: > 0 and <= 500 } &&
            c.Paths.All(p => p is { Length: > 0 and <= 1000 }));

    private static DateTime Utc(DateTime instant) => DateTime.SpecifyKind(instant, DateTimeKind.Utc);
    internal static bool ValidName(string? name) =>
        name is { Length: > 0 and <= 64 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal sealed record SnapshotWork(string Source, string? Mapped, Guid? PreviousPackage, DateTime AfterUtc, DateTime ThroughUtc,
        int Published101, int Update101, int Edition101, int Published57, int Update57, int Edition57, bool Manual, EncFeatureChange[] Changes, EncFeatureChange[] SinceSnapshot) {
        public ProductSpecification? Repair { get; init; }

        /// <summary>Tracks selected during the current scan transaction. The serialized snapshot does not need these selection details.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public Guid[] TracksToMark { get; init; } = [];
    }
}
