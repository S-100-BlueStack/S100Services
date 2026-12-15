using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Operations;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>
/// Stores product workflow state in normalized SQL tables. S-128 is deliberately not used as temporary workflow storage.
/// </summary>
public sealed class ProductRepository(DbConnectionFactory connectionFactory) : IProductRepository, IProductWorkflowRepository
{
    private static readonly DateTime MaxDate = new(9999, 12, 31);
    private readonly DbConnectionFactory _connectionFactory = connectionFactory;

    /// <inheritdoc/>
    public async Task AppendAsync(string name, ProductState state, string productSpecification, uint editionNo, uint? updateNo, string? owner = null, byte[]? attachment = null, string? attachmentFileName = null, string? errorCode = null, string? errorMessage = null) {
        var specification = ParseProductSpecification(productSpecification);
        var track = await GetOrCreateTrackAsync(name, specification, GetEngine(specification), checked((int)editionNo), checked((int)(updateNo ?? 0)));

        // IC-ENC rejection currently enters through the legacy state append path. Supply a useful
        // client-facing reason until the mail integration can provide its more specific message.
        if (state == ProductState.Rejected) {
            errorCode ??= "IC_ENC_REJECTED";
            errorMessage ??= "IC-ENC rejected the dataset. Download the available report for details.";
        }

        using var connection = _connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var occurredAtUtc = DateTime.UtcNow;

        await connection.ExecuteAsync("""
            UPDATE dbo.ProductExportTrack
            SET state = @State,
                published_edition = CASE WHEN @State = 13 THEN @Edition ELSE published_edition END,
                published_update = CASE WHEN @State = 13 THEN @Update ELSE published_update END,
                candidate_edition = CASE WHEN @State = 13 THEN NULL WHEN @State IN (1, 5, 7, 14, 15) THEN candidate_edition ELSE @Edition END,
                candidate_update = CASE WHEN @State = 13 THEN NULL WHEN @State IN (1, 5, 7, 14, 15) THEN candidate_update ELSE @Update END,
                candidate_previous_state = CASE WHEN @State = 13 THEN NULL ELSE candidate_previous_state END,
                updated_at_utc = @OccurredAtUtc
            WHERE product_export_track_id = @TrackId;

            INSERT INTO dbo.ProductStateHistory
                (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc, error_code, error_message)
            VALUES
                (@HistoryId, @TrackId, @State, @Edition, @Update, @Owner, @OccurredAtUtc, @ErrorCode, @ErrorMessage);
            """, new {
                TrackId = track.Id,
                State = state,
                Edition = checked((int)editionNo),
                Update = checked((int)(updateNo ?? 0)),
                Owner = owner,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                OccurredAtUtc = occurredAtUtc,
                HistoryId = Guid.NewGuid()
            }, transaction);

        if (attachment is not null) {
            await connection.ExecuteAsync("""
                INSERT INTO dbo.ProductArtifact
                    (product_artifact_id, product_export_track_id, product_revision_id, artifact_kind, file_name, media_type, content, sha256, created_at_utc)
                VALUES
                    (@ArtifactId, @TrackId, NULL, @Kind, @FileName, @MediaType, @Content, HASHBYTES('SHA2_256', @Content), @OccurredAtUtc);
                """, new {
                    ArtifactId = Guid.NewGuid(),
                    TrackId = track.Id,
                    Kind = ProductArtifactKind.ValidationReport.ToString(),
                    FileName = attachmentFileName ?? "attachment.bin",
                    MediaType = "application/octet-stream",
                    Content = attachment,
                    OccurredAtUtc = occurredAtUtc
                }, transaction);
        }

        transaction.Commit();
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<ProductRecord>> GetCurrentAsync() {
        using var connection = _connectionFactory.Create();
        return await connection.QueryAsync<ProductRecord>(CurrentRecordsSql);
    }

    /// <inheritdoc/>
    public async Task<ProductRecord?> GetCurrentByNameAsync(string name) {
        using var connection = _connectionFactory.Create();
        return await connection.QueryFirstOrDefaultAsync<ProductRecord>($"{CurrentRecordsSql}\nAND Name = @Name", new { Name = name });
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<ProductRecord>> GetCurrentByNamesAsync(IEnumerable<string> names) {
        var requestedNames = names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (requestedNames.Length == 0)
            return [];

        using var connection = _connectionFactory.Create();
        return await connection.QueryAsync<ProductRecord>($"{CurrentRecordsSql}\nAND Name IN @Names", new { Names = requestedNames });
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<ProductRecord>> GetCurrentByNamesAsync(IEnumerable<string> names, ProductSpecification productSpecification) {
        var requestedNames = names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (requestedNames.Length == 0)
            return [];

        using var connection = _connectionFactory.Create();
        return await connection.QueryAsync<ProductRecord>($"{CurrentTrackRecordsSql}\nWHERE p.dataset_name IN @Names AND t.product_specification = @ProductSpecification", new { Names = requestedNames, ProductSpecification = productSpecification.ToString() });
    }

    /// <inheritdoc/>
    public async Task<DateTime?> GetLastSuccessfulRunUtcAsync(string jobName) {
        using var connection = _connectionFactory.Create();
        return await connection.QueryFirstOrDefaultAsync<DateTime?>("""
            SELECT TOP 1 last_successful_run_utc
            FROM dbo.JobRunState
            WHERE job_name = @JobName
            ORDER BY id DESC;
            """, new { JobName = jobName });
    }

    /// <inheritdoc/>
    public async Task SetSuccessfulRunUtcAsync(string jobName, DateTime dateTime) {
        using var connection = _connectionFactory.Create();
        await connection.ExecuteAsync("""
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            UPDATE dbo.JobRunState WITH (UPDLOCK, HOLDLOCK)
            SET last_successful_run_utc = @LastSuccessfulRunUtc WHERE job_name = @JobName;
            IF @@ROWCOUNT = 0
                INSERT INTO dbo.JobRunState (job_name, last_successful_run_utc) VALUES (@JobName, @LastSuccessfulRunUtc);
            COMMIT TRANSACTION;
            """, new { JobName = jobName, LastSuccessfulRunUtc = dateTime });
    }

    /// <inheritdoc/>
    public async Task<string[]> GetIneligbleProductsAsync() {
        using var connection = _connectionFactory.Create();
        var result = await connection.QueryAsync<string>("""
            SELECT DISTINCT p.dataset_name
            FROM dbo.Product p
            INNER JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id
            WHERE t.state IN @States
               OR EXISTS (
                    SELECT 1
                    FROM dbo.ProductExportTrackFreezeHold freeze
                    WHERE freeze.product_export_track_id = t.product_export_track_id
               );
            """, new { States = new[] { ProductState.Frozen, ProductState.InTransit, ProductState.ChangesDetected, ProductState.Exporting, ProductState.Validating } });
        return [.. result];
    }

    /// <inheritdoc/>
    public async Task<string[]> GetEligibleProductsAsync() {
        using var connection = _connectionFactory.Create();
        var result = await connection.QueryAsync<string>("""
            SELECT p.dataset_name
            FROM dbo.Product p
            WHERE NOT EXISTS (
                SELECT 1
                FROM dbo.ProductExportTrack t
                LEFT JOIN dbo.ProductExportTrackFreezeHold freeze ON freeze.product_export_track_id = t.product_export_track_id
                WHERE t.product_id = p.product_id
                  AND (t.state IN @States OR freeze.product_export_track_id IS NOT NULL)
            );
            """, new { States = new[] { ProductState.Frozen, ProductState.InTransit, ProductState.ChangesDetected, ProductState.Exporting, ProductState.Validating } });
        return [.. result];
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<ProductRecord>> GetHistoryByNameAsync(string name) {
        using var connection = _connectionFactory.Create();
        return await connection.QueryAsync<ProductRecord>($"{HistorySql}\nWHERE p.dataset_name = @Name\nORDER BY h.occurred_at_utc DESC", new { Name = name, MaxDate });
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<ProductRecord>> GetHistoryAsync(DateTime fromInclusive, DateTime toExclusive) {
        using var connection = _connectionFactory.Create();
        return await connection.QueryAsync<ProductRecord>($"{HistorySql}\nWHERE h.occurred_at_utc >= @FromInclusive AND h.occurred_at_utc < @ToExclusive\nORDER BY h.occurred_at_utc DESC", new { FromInclusive = fromInclusive, ToExclusive = toExclusive, MaxDate });
    }

    /// <inheritdoc/>
    public async Task<ProductExportTrackRecord?> GetTrackAsync(string datasetName, ProductSpecification productSpecification, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<ProductExportTrackRecord>(new CommandDefinition(TrackSelectSql, new { DatasetName = datasetName, ProductSpecification = productSpecification.ToString() }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProductExportTrackRecord>> GetTracksAsync(string datasetName, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        var tracks = await connection.QueryAsync<ProductExportTrackRecord>(new CommandDefinition($"{TrackSelectBaseSql}\nWHERE p.dataset_name = @DatasetName;", new { DatasetName = datasetName }, cancellationToken: cancellationToken));
        return tracks.ToArray();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProductExportTrackRecord>> GetTracksByNamesAsync(IEnumerable<string> datasetNames, CancellationToken cancellationToken = default) {
        var names = datasetNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var tracks = new List<ProductExportTrackRecord>();
        if (names.Length == 0)
            return tracks;
        using var connection = _connectionFactory.Create();
        foreach (var batch in names.Chunk(1000)) {
            var rows = await connection.QueryAsync<ProductExportTrackRecord>(new CommandDefinition($"{TrackSelectBaseSql}\nWHERE p.dataset_name IN @Names;", new { Names = batch }, cancellationToken: cancellationToken));
            tracks.AddRange(rows);
        }
        return tracks;
    }

    /// <inheritdoc/>
    public async Task<ProductExportTrackRecord> GetOrCreateTrackAsync(string datasetName, ProductSpecification productSpecification, ExportEngineKind engine, int publishedEdition, int publishedUpdate, CancellationToken cancellationToken = default) {
        if (string.IsNullOrWhiteSpace(datasetName))
            throw new ArgumentException("A dataset name is required.", nameof(datasetName));
        if (publishedEdition < 0)
            throw new ArgumentOutOfRangeException(nameof(publishedEdition));
        if (publishedUpdate < 0)
            throw new ArgumentOutOfRangeException(nameof(publishedUpdate));

        using var connection = _connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        var track = await GetOrCreateTrackAsync(connection, transaction, datasetName, productSpecification, engine, publishedEdition, publishedUpdate, cancellationToken);
        transaction.Commit();
        return track;
    }

    internal static async Task<ProductExportTrackRecord> GetOrCreateTrackAsync(IDbConnection connection, IDbTransaction transaction,
        string datasetName, ProductSpecification productSpecification, ExportEngineKind engine, int publishedEdition, int publishedUpdate, CancellationToken cancellationToken) {
        var now = DateTime.UtcNow;

        var productId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT product_id
            FROM dbo.Product WITH (UPDLOCK, HOLDLOCK)
            WHERE dataset_name = @DatasetName;
            """, new { DatasetName = datasetName }, transaction, cancellationToken: cancellationToken));

        if (!productId.HasValue) {
            productId = Guid.NewGuid();
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.Product (product_id, dataset_name, created_at_utc)
                VALUES (@ProductId, @DatasetName, @Now);
                """, new { ProductId = productId, DatasetName = datasetName, Now = now }, transaction, cancellationToken: cancellationToken));
        }

        var trackId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT product_export_track_id
            FROM dbo.ProductExportTrack WITH (UPDLOCK, HOLDLOCK)
            WHERE product_id = @ProductId AND product_specification = @ProductSpecification;
            """, new { ProductId = productId, ProductSpecification = productSpecification.ToString() }, transaction, cancellationToken: cancellationToken));

        if (!trackId.HasValue) {
            trackId = Guid.NewGuid();
            var historyId = Guid.NewGuid();
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ProductExportTrack
                    (product_export_track_id, product_id, product_specification, export_engine, state, published_edition, published_update, updated_at_utc)
                VALUES
                    (@TrackId, @ProductId, @ProductSpecification, @Engine, @State, @PublishedEdition, @PublishedUpdate, @Now);

                INSERT INTO dbo.ProductStateHistory
                    (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
                VALUES
                    (@HistoryId, @TrackId, @State, @PublishedEdition, @PublishedUpdate, 'system', @Now);
                """, new {
                    TrackId = trackId,
                    ProductId = productId,
                    ProductSpecification = productSpecification.ToString(),
                    Engine = engine.ToString(),
                    State = ProductState.Idle,
                    PublishedEdition = publishedEdition,
                    PublishedUpdate = publishedUpdate,
                    HistoryId = historyId,
                    Now = now
                }, transaction, cancellationToken: cancellationToken));
        }

        return await connection.QuerySingleAsync<ProductExportTrackRecord>(new CommandDefinition(TrackSelectByIdSql, new { TrackId = trackId }, transaction, cancellationToken: cancellationToken));
    }

    /// <summary>Checks whether the track can become ChangesDetected before a detector selects it for mutation.</summary>
    /// <param name="track">Current workflow track with its hold projection.</param>
    /// <returns>Whether the track is eligible for the detector transition.</returns>
    internal static bool CanMarkChangesDetected(ProductExportTrackRecord track) =>
        !track.IsManuallyFrozen && track.State is (ProductState.Idle or ProductState.Error or ProductState.ReadyForDistribution);

    /// <summary>Sets ChangesDetected while preserving candidates and guarding against concurrent holds or state changes.</summary>
    /// <param name="connection">Open System database connection.</param>
    /// <param name="transaction">Transaction that owns the state and history writes.</param>
    /// <param name="trackIds">Exact track identities to consider.</param>
    /// <param name="owner">Actor recorded in state history.</param>
    /// <param name="token">Cancels the SQL write.</param>
    /// <returns>The number of tracks that changed state.</returns>
    internal static Task<int> MarkChangesDetectedAsync(IDbConnection connection, IDbTransaction transaction, Guid[] trackIds,
        string owner, CancellationToken token) =>
        connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            DECLARE @Changed TABLE (TrackId uniqueidentifier, Edition int, UpdateNumber int, AtUtc datetime2(7));
            UPDATE t SET state = @Pending, updated_at_utc = SYSUTCDATETIME(),
                candidate_previous_state = CASE WHEN t.candidate_edition IS NULL
                    THEN COALESCE(t.candidate_previous_state, @Idle) ELSE t.candidate_previous_state END
            OUTPUT inserted.product_export_track_id, COALESCE(inserted.candidate_edition, inserted.published_edition),
                COALESCE(inserted.candidate_update, inserted.published_update), inserted.updated_at_utc INTO @Changed
            FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) JOIN dbo.Product p ON p.product_id = t.product_id
            WHERE t.product_export_track_id IN @TrackIds
              AND t.state IN @Eligible
              AND NOT EXISTS (
                 SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WITH (UPDLOCK, HOLDLOCK)
                 WHERE h.product_export_track_id = t.product_export_track_id
              )
              AND NOT EXISTS (
                 SELECT 1 FROM dbo.EncPackage ep WITH (UPDLOCK, HOLDLOCK)
                 WHERE ep.is_paused = 1 AND ((t.product_specification = 'S101' AND ep.source_dataset_name = p.dataset_name)
                     OR (t.product_specification = 'S57' AND ep.s57_dataset_name = p.dataset_name))
              );
            INSERT dbo.ProductStateHistory(product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
            SELECT NEWID(), TrackId, @Pending, Edition, UpdateNumber, @Owner, AtUtc FROM @Changed;
            SELECT COUNT(*) FROM @Changed;
            """, new { TrackIds = trackIds, Owner = owner, Pending = ProductState.ChangesDetected, Idle = ProductState.Idle,
                Eligible = new[] { (int)ProductState.Idle, (int)ProductState.Error, (int)ProductState.ReadyForDistribution } },
            transaction, cancellationToken: token));

    /// <inheritdoc/>
    public async Task BeginExportAsync(Guid trackId, int candidateEdition, int candidateUpdate, string? owner, DateTime occurredAtUtc, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        var affected = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE t
            SET candidate_previous_state = CASE
                    WHEN state = @ChangesDetected AND candidate_previous_state IS NOT NULL THEN
                        CASE WHEN candidate_previous_state IN (@Error, @Rejected) THEN @Idle ELSE candidate_previous_state END
                    WHEN state IN (@Error, @Rejected) THEN
                        CASE WHEN candidate_previous_state IS NULL OR candidate_previous_state IN (@Error, @Rejected)
                            THEN @Idle ELSE candidate_previous_state END
                    ELSE state END,
                state = @State,
                candidate_edition = @CandidateEdition,
                candidate_update = @CandidateUpdate,
                updated_at_utc = @OccurredAtUtc
            FROM dbo.ProductExportTrack t
            WHERE t.product_export_track_id = @TrackId
              AND t.state NOT IN (@Frozen, @InTransit, @Exporting, @Validating, @Ready, @Accepted, @Rejected)
              AND NOT EXISTS (
                  SELECT 1 FROM dbo.ProductExportTrackFreezeHold WITH (UPDLOCK, HOLDLOCK)
                  WHERE product_export_track_id = @TrackId
              )
              AND NOT EXISTS (
                  SELECT 1 FROM dbo.ProductDelivery d WITH (UPDLOCK, HOLDLOCK)
                  INNER JOIN dbo.ProductRevision r ON r.product_revision_id = d.product_revision_id
                  WHERE d.product_export_track_id = t.product_export_track_id
                    AND t.candidate_edition IS NOT NULL AND t.candidate_update IS NOT NULL
                    AND r.edition_number = t.candidate_edition AND r.update_number = t.candidate_update
                    AND d.status <> 'NotDelivered'
                    AND NOT (d.status = 'Rejected' AND t.state = @Rejected)
                    AND r.product_revision_id = (SELECT TOP (1) current_revision.product_revision_id
                        FROM dbo.ProductRevision current_revision
                        WHERE current_revision.product_export_track_id = t.product_export_track_id
                          AND current_revision.edition_number = t.candidate_edition AND current_revision.update_number = t.candidate_update
                        ORDER BY current_revision.created_at_utc DESC, current_revision.product_revision_id DESC)
              );

            IF @@ROWCOUNT = 1
                INSERT INTO dbo.ProductStateHistory
                    (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
                VALUES
                    (@HistoryId, @TrackId, @State, @CandidateEdition, @CandidateUpdate, @Owner, @OccurredAtUtc);
            """, new {
                TrackId = trackId,
                State = ProductState.Exporting,
                CandidateEdition = candidateEdition,
                CandidateUpdate = candidateUpdate,
                Owner = owner,
                OccurredAtUtc = occurredAtUtc,
                HistoryId = Guid.NewGuid(),
                Frozen = ProductState.Frozen,
                InTransit = ProductState.InTransit,
                Exporting = ProductState.Exporting,
                Validating = ProductState.Validating,
                Ready = ProductState.ReadyForDistribution,
                Accepted = ProductState.AcceptedForDistribution,
                Error = ProductState.Error,
                Rejected = ProductState.Rejected,
                ChangesDetected = ProductState.ChangesDetected,
                Idle = ProductState.Idle
            }, cancellationToken: cancellationToken));

        if (affected == 0)
            throw new InvalidOperationException("The export track changed state before the export could start.");
    }

    /// <inheritdoc/>
    public async Task SetStateAsync(Guid trackId, ProductState state, string? owner, DateTime occurredAtUtc, string? errorCode = null, string? errorMessage = null, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ProductExportTrack
            SET state = @State, updated_at_utc = @OccurredAtUtc
            WHERE product_export_track_id = @TrackId;

            INSERT INTO dbo.ProductStateHistory
                (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc, error_code, error_message)
            SELECT @HistoryId, product_export_track_id, @State,
                   COALESCE(candidate_edition, published_edition), COALESCE(candidate_update, published_update),
                   @Owner, @OccurredAtUtc, @ErrorCode, @ErrorMessage
            FROM dbo.ProductExportTrack
            WHERE product_export_track_id = @TrackId;
            """, new { TrackId = trackId, State = state, Owner = owner, OccurredAtUtc = occurredAtUtc, ErrorCode = errorCode, ErrorMessage = errorMessage, HistoryId = Guid.NewGuid() }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    public async Task<Guid> CompleteExportWithHistoryAsync(Guid trackId, string? owner, DateTime occurredAtUtc, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        var historyId = Guid.NewGuid();
        // The ready state and its immutable identity must commit together. A guessed
        // latest row could belong to another operation or independent product track.
        var insertedId = await connection.QuerySingleAsync<Guid>(new CommandDefinition("""
            UPDATE dbo.ProductExportTrack
            SET state = @Ready, updated_at_utc = @OccurredAtUtc
            WHERE product_export_track_id = @TrackId AND state = @Validating
              AND candidate_edition IS NOT NULL AND candidate_update IS NOT NULL;
            IF @@ROWCOUNT <> 1
                THROW 51080, 'The export completion state is not eligible.', 1;

            INSERT INTO dbo.ProductStateHistory
                (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
            OUTPUT INSERTED.product_state_history_id
            SELECT @HistoryId, product_export_track_id, @Ready, candidate_edition, candidate_update, @Owner, @OccurredAtUtc
            FROM dbo.ProductExportTrack WHERE product_export_track_id = @TrackId;
            """, new { TrackId = trackId, HistoryId = historyId, Ready = ProductState.ReadyForDistribution,
                Validating = ProductState.Validating, Owner = owner, OccurredAtUtc = occurredAtUtc },
            transaction, cancellationToken: cancellationToken));
        transaction.Commit();
        return insertedId;
    }

    /// <inheritdoc/>
    public async Task DiscardCandidateAsync(Guid trackId, string? owner, DateTime occurredAtUtc, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);

        await DiscardCandidateAsync(connection, transaction, trackId, owner, occurredAtUtc, cancellationToken);
        transaction.Commit();
    }

    /// <summary>Retires an exact candidate in an existing transaction.</summary>
    internal static async Task DiscardCandidateAsync(IDbConnection connection, IDbTransaction transaction, Guid trackId, string? owner,
        DateTime occurredAtUtc, CancellationToken cancellationToken) {
        var candidate = await connection.QuerySingleOrDefaultAsync<CandidateCancellationState>(new CommandDefinition("""
            SELECT state AS State, candidate_previous_state AS PreviousState,
                   candidate_edition AS CandidateEdition,
                   candidate_update AS CandidateUpdate,
                   CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductExportTrackFreezeHold h WITH (UPDLOCK, HOLDLOCK)
                       WHERE h.product_export_track_id = t.product_export_track_id) THEN 1 ELSE 0 END) AS IsFrozen
            FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK)
            WHERE product_export_track_id = @TrackId;
            """, new { TrackId = trackId }, transaction, cancellationToken: cancellationToken));

        if (candidate is null || candidate.IsFrozen || !ProductCandidateRecovery.CanDiscard(candidate.State, candidate.PreviousState,
            candidate.CandidateEdition, candidate.CandidateUpdate))
            throw new InvalidOperationException("The product track has no eligible unsent candidate to discard.");

        if (await ProductCandidateDeliveryGuard.IsBlockedAsync(connection, transaction, trackId,
            candidate.CandidateEdition, candidate.CandidateUpdate, candidate.State, cancellationToken))
            throw new InvalidOperationException("The Product candidate has a protected delivery and cannot be discarded.");

        var previousState = ProductCandidateRecovery.RestoredState(candidate.PreviousState);
        var restoredAtUtc = occurredAtUtc.AddTicks(1);

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ProductStateHistory
                (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
            SELECT @CancelledHistoryId, product_export_track_id, @CancelledState,
                   COALESCE(candidate_edition, published_edition), COALESCE(candidate_update, published_update),
                   @Owner, @OccurredAtUtc
            FROM dbo.ProductExportTrack
            WHERE product_export_track_id = @TrackId;

            UPDATE dbo.ProductExportTrack
            SET state = @PreviousState,
                candidate_edition = NULL,
                candidate_update = NULL,
                candidate_previous_state = NULL,
                updated_at_utc = @RestoredAtUtc
            WHERE product_export_track_id = @TrackId;

            INSERT INTO dbo.ProductStateHistory
                (product_state_history_id, product_export_track_id, state, edition_number, update_number, owner, occurred_at_utc)
            SELECT @RestoredHistoryId, product_export_track_id, @PreviousState,
                   published_edition, published_update,
                   @Owner, @RestoredAtUtc
            FROM dbo.ProductExportTrack
            WHERE product_export_track_id = @TrackId;
            """, new {
                TrackId = trackId,
                CancelledState = ProductState.Cancelled,
                CancelledHistoryId = Guid.NewGuid(),
                PreviousState = previousState,
                RestoredHistoryId = Guid.NewGuid(),
                Owner = owner,
                OccurredAtUtc = occurredAtUtc,
                RestoredAtUtc = restoredAtUtc
            }, transaction, cancellationToken: cancellationToken));

    }

    /// <inheritdoc/>
    public async Task<Guid> AddRevisionAsync(ProductRevisionWrite revision, CancellationToken cancellationToken = default) {
        var revisionId = Guid.NewGuid();
        using var connection = _connectionFactory.Create();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ProductRevision
                (product_revision_id, product_export_track_id, revision_type, edition_number, update_number, dataset_yaml, change_summary_yaml, created_by, created_at_utc)
            VALUES
                (@RevisionId, @TrackId, @RevisionType, @Edition, @Update, @DatasetYaml, @ChangeSummaryYaml, @CreatedBy, @CreatedAtUtc);
            """, new {
                RevisionId = revisionId,
                revision.TrackId,
                RevisionType = revision.RevisionType.ToString(),
                revision.Edition,
                revision.Update,
                revision.DatasetYaml,
                revision.ChangeSummaryYaml,
                revision.CreatedBy,
                revision.CreatedAtUtc
            }, cancellationToken: cancellationToken));
        return revisionId;
    }

    /// <inheritdoc/>
    public async Task AddArtifactAsync(ProductArtifactWrite artifact, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ProductArtifact
                (product_artifact_id, product_export_track_id, product_revision_id, artifact_kind, file_name, media_type, content, sha256, metadata_json, created_at_utc)
            VALUES
                (@ArtifactId, @TrackId, @RevisionId, @Kind, @FileName, @MediaType, @Content, @Sha256, @MetadataJson, @CreatedAtUtc);
            """, new {
                ArtifactId = Guid.NewGuid(),
                artifact.TrackId,
                artifact.RevisionId,
                Kind = artifact.Kind.ToString(),
                artifact.FileName,
                artifact.MediaType,
                artifact.Content,
                Sha256 = artifact.ComputeSha256(),
                artifact.MetadataJson,
                artifact.CreatedAtUtc
            }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    public async Task<bool> SetManualFreezeAsync(Guid trackId, string? owner, DateTime occurredAtUtc, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>(new CommandDefinition($$"""
            INSERT INTO dbo.ProductExportTrackFreezeHold
                (product_export_track_id, frozen_at_utc, frozen_by)
            SELECT @TrackId, @OccurredAtUtc, @Owner
            WHERE EXISTS (
                SELECT 1
                FROM dbo.ProductExportTrack t WITH (UPDLOCK, HOLDLOCK) JOIN dbo.Product p ON p.product_id = t.product_id
                WHERE t.product_export_track_id = @TrackId AND t.product_specification = 'S102'
                  AND t.state IN @AllowedStates AND NOT {{ActiveWorkPredicate(locked: true)}}
            )
              AND NOT EXISTS (
                SELECT 1
                FROM dbo.ProductExportTrackFreezeHold WITH (UPDLOCK, HOLDLOCK)
                WHERE product_export_track_id = @TrackId
            );

            SELECT CONVERT(bit, CASE WHEN @@ROWCOUNT = 1 THEN 1 ELSE 0 END);
            """, new { TrackId = trackId, Owner = owner, OccurredAtUtc = occurredAtUtc,
                AllowedStates = ProductActionService.HoldStates }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    public async Task<bool> ClearManualFreezeAsync(Guid trackId, string? owner, DateTime occurredAtUtc, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>(new CommandDefinition($$"""
            DELETE FROM dbo.ProductExportTrackFreezeHold
            WHERE product_export_track_id = @TrackId
              AND EXISTS (SELECT 1 FROM dbo.ProductExportTrack t WITH (UPDLOCK,HOLDLOCK)
                  JOIN dbo.Product p ON p.product_id = t.product_id
                  WHERE t.product_export_track_id = @TrackId AND t.product_specification = 'S102'
                    AND NOT {{ActiveWorkPredicate(locked: true)}})
              AND NOT EXISTS (
                SELECT 1 FROM dbo.Job j
                JOIN dbo.ProductRevision r ON r.product_revision_id = j.revision_id
                WHERE r.product_export_track_id = @TrackId AND j.job_type IN (2, 3) AND j.state = 1
                  AND j.lease_expires_at_utc > TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'));

            SELECT CONVERT(bit, CASE WHEN @@ROWCOUNT = 1 THEN 1 ELSE 0 END);
            """, new { TrackId = trackId }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    public async Task<Guid?> GetLatestRevisionIdAsync(Guid trackId, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT TOP 1 product_revision_id
            FROM dbo.ProductRevision
            WHERE product_export_track_id = @TrackId
            ORDER BY created_at_utc DESC, product_revision_id DESC;
            """, new { TrackId = trackId }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProductArtifactReference>> GetValidationArtifactsAsync(Guid productRevisionId, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        var artifacts = await connection.QueryAsync<ProductArtifactReference>(new CommandDefinition("""
            -- Keep this projection in ProductArtifactReference constructor order; Dapper materializes positional records by column order.
            SELECT product_artifact_id AS Id, product_export_track_id AS TrackId,
                   artifact_kind AS Kind, file_name AS FileName, media_type AS MediaType, created_at_utc AS CreatedAtUtc,
                   product_revision_id AS RevisionId
            FROM dbo.ProductArtifact
            WHERE product_revision_id = @ProductRevisionId
              AND artifact_kind IN @Kinds
            ORDER BY created_at_utc DESC, product_artifact_id DESC;
            """, new {
                ProductRevisionId = productRevisionId,
                Kinds = new[] { ProductArtifactKind.ValidationReport.ToString(), ProductArtifactKind.ValidationDiagnostic.ToString(), ProductArtifactKind.IcEncReport.ToString() }
            }, cancellationToken: cancellationToken));
        return artifacts.ToArray();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProductArtifactReference>> GetValidationArtifactHistoryAsync(Guid trackId, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        var artifacts = await connection.QueryAsync<ProductArtifactReference>(new CommandDefinition("""
            -- Keep this projection in ProductArtifactReference constructor order; Dapper materializes positional records by column order.
            SELECT product_artifact_id AS Id, product_export_track_id AS TrackId,
                   artifact_kind AS Kind, file_name AS FileName, media_type AS MediaType, created_at_utc AS CreatedAtUtc,
                   product_revision_id AS RevisionId
            FROM dbo.ProductArtifact
            WHERE product_export_track_id = @TrackId
              AND artifact_kind IN @Kinds
            ORDER BY created_at_utc DESC, product_artifact_id DESC;
            """, new {
                TrackId = trackId,
                Kinds = new[] { ProductArtifactKind.ValidationReport.ToString(), ProductArtifactKind.ValidationDiagnostic.ToString(), ProductArtifactKind.IcEncReport.ToString() }
            }, cancellationToken: cancellationToken));
        return artifacts.ToArray();
    }

    /// <inheritdoc/>
    public async Task<ProductArtifactContent?> GetValidationArtifactAsync(string datasetName, Guid artifactId, CancellationToken cancellationToken = default) {
        using var connection = _connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<ProductArtifactContent>(new CommandDefinition("""
            SELECT a.product_artifact_id AS Id, a.file_name AS FileName, a.media_type AS MediaType, a.content AS Content
            FROM dbo.ProductArtifact a
            INNER JOIN dbo.ProductExportTrack t ON t.product_export_track_id = a.product_export_track_id
            INNER JOIN dbo.Product p ON p.product_id = t.product_id
            WHERE a.product_artifact_id = @ArtifactId
              AND p.dataset_name = @DatasetName
              AND a.artifact_kind IN @Kinds;
            """, new {
                ArtifactId = artifactId,
                DatasetName = datasetName,
                Kinds = new[] { ProductArtifactKind.ValidationReport.ToString(), ProductArtifactKind.ValidationDiagnostic.ToString(), ProductArtifactKind.IcEncReport.ToString() }
            }, cancellationToken: cancellationToken));
    }

    private static ProductSpecification ParseProductSpecification(string value) => value.Trim().ToUpperInvariant() switch {
        "S-57" or "S57" => ProductSpecification.S57,
        "S-102" or "S102" => ProductSpecification.S102,
        "S-122" or "S122" => ProductSpecification.S122,
        "S-101" or "S101" or "S-128" or "S128" => ProductSpecification.S101,
        _ => throw new ArgumentException($"Unsupported product specification '{value}'.", nameof(value))
    };

    private static ExportEngineKind GetEngine(ProductSpecification specification) => specification switch {
        ProductSpecification.S57 or ProductSpecification.S101 => ExportEngineKind.IsoIec8211,
        ProductSpecification.S102 => ExportEngineKind.Hdf5,
        ProductSpecification.S122 => ExportEngineKind.Gml,
        _ => throw new ArgumentOutOfRangeException(nameof(specification), specification, null)
    };

    private const string CurrentRecordsSql = """
        WITH RankedTracks AS (
            SELECT h.product_state_history_id AS Id, p.dataset_name AS Name,
                   CASE WHEN freeze.product_export_track_id IS NULL THEN t.state ELSE 5 END AS State,
                   t.product_specification AS ProductSpecification,
                   COALESCE(t.candidate_edition, t.published_edition) AS EditionNo,
                   COALESCE(t.candidate_update, t.published_update) AS UpdateNo,
                   h.owner AS Owner, h.error_code AS ErrorCode, h.error_message AS ErrorMessage,
                   h.occurred_at_utc AS Date_From,
                   CAST('9999-12-31T00:00:00' AS datetime2) AS Date_to,
                   CONVERT(bit, CASE WHEN freeze.product_export_track_id IS NULL THEN 0 ELSE 1 END) AS IsManuallyFrozen,
                   ROW_NUMBER() OVER (PARTITION BY p.product_id ORDER BY CASE t.product_specification WHEN 'S101' THEN 0 ELSE 1 END, t.updated_at_utc DESC) AS RowNumber
            FROM dbo.Product p
            INNER JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id
            LEFT JOIN dbo.ProductExportTrackFreezeHold freeze ON freeze.product_export_track_id = t.product_export_track_id
            OUTER APPLY (
                SELECT TOP 1 * FROM dbo.ProductStateHistory h
                WHERE h.product_export_track_id = t.product_export_track_id
                ORDER BY h.occurred_at_utc DESC, h.product_state_history_id DESC
            ) h
        )
        SELECT Id, Name, State, ProductSpecification, EditionNo, UpdateNo, Owner, Date_From, Date_to, ErrorCode, ErrorMessage, IsManuallyFrozen
        FROM RankedTracks
        WHERE RowNumber = 1
        """;

    private const string CurrentTrackRecordsSql = """
        SELECT h.product_state_history_id AS Id, p.dataset_name AS Name,
               CASE WHEN freeze.product_export_track_id IS NULL THEN t.state ELSE 5 END AS State,
               t.product_specification AS ProductSpecification,
               COALESCE(t.candidate_edition, t.published_edition) AS EditionNo,
               COALESCE(t.candidate_update, t.published_update) AS UpdateNo,
               h.owner AS Owner, h.error_code AS ErrorCode, h.error_message AS ErrorMessage,
               h.occurred_at_utc AS Date_From,
               CAST('9999-12-31T00:00:00' AS datetime2) AS Date_to,
               CONVERT(bit, CASE WHEN freeze.product_export_track_id IS NULL THEN 0 ELSE 1 END) AS IsManuallyFrozen
        FROM dbo.Product p
        INNER JOIN dbo.ProductExportTrack t ON t.product_id = p.product_id
        LEFT JOIN dbo.ProductExportTrackFreezeHold freeze ON freeze.product_export_track_id = t.product_export_track_id
        OUTER APPLY (
            SELECT TOP 1 * FROM dbo.ProductStateHistory h
            WHERE h.product_export_track_id = t.product_export_track_id
            ORDER BY h.occurred_at_utc DESC, h.product_state_history_id DESC
        ) h
        """;

    private const string HistorySql = """
        SELECT h.product_state_history_id AS Id, p.dataset_name AS Name, h.state AS State,
               t.product_specification AS ProductSpecification, h.edition_number AS EditionNo,
               h.update_number AS UpdateNo, h.owner AS Owner, h.error_code AS ErrorCode,
               h.error_message AS ErrorMessage, h.occurred_at_utc AS Date_From,
               COALESCE(LEAD(h.occurred_at_utc) OVER (
                   PARTITION BY h.product_export_track_id
                   ORDER BY h.occurred_at_utc, h.product_state_history_id
               ), @MaxDate) AS Date_to,
               CONVERT(bit, CASE WHEN freeze.product_export_track_id IS NULL THEN 0 ELSE 1 END) AS IsManuallyFrozen
        FROM dbo.ProductStateHistory h
        INNER JOIN dbo.ProductExportTrack t ON t.product_export_track_id = h.product_export_track_id
        INNER JOIN dbo.Product p ON p.product_id = t.product_id
        LEFT JOIN dbo.ProductExportTrackFreezeHold freeze ON freeze.product_export_track_id = t.product_export_track_id
        """;

    /// <summary>Finds unfinished work for a track or its package, including pre-reservation publication jobs.</summary>
    internal static string ActiveWorkPredicate(bool locked = false, string jobFilter = "1 = 1") => $$"""
        EXISTS (SELECT 1 FROM dbo.Job j {{(locked ? "WITH (UPDLOCK, HOLDLOCK)" : "")}}
            WHERE j.finished_at_utc IS NULL AND ({{jobFilter}}) AND (
                (j.job_type = 2 AND t.product_specification IN ('S101','S57') AND
                    (j.work_key = p.dataset_name OR JSON_VALUE(j.payload, '$.Mapped') = p.dataset_name)) OR
                (j.job_type = 11 AND t.product_specification = 'S102' AND j.work_key = p.dataset_name) OR
                (j.job_type = 12 AND t.product_specification = 'S102' AND JSON_VALUE(j.payload, '$.DatasetName') = p.dataset_name) OR
                EXISTS (SELECT 1 FROM dbo.ProductRevision jr WHERE jr.product_export_track_id = t.product_export_track_id
                    AND (jr.product_revision_id = j.revision_id OR jr.product_revision_id = j.related_revision_id)) OR
                EXISTS (SELECT 1 FROM dbo.EncPackage ep WHERE j.package_id = ep.package_id AND
                    ((t.product_specification = 'S101' AND ep.source_dataset_name = p.dataset_name) OR
                     (t.product_specification = 'S57' AND ep.s57_dataset_name = p.dataset_name)))))
        """;

    /// <summary>Reads exact tracks with update locks for an operator mutation, including the unfinished-work range.</summary>
    internal static async Task<ProductExportTrackRecord[]> ReadActionTracksAsync(IDbConnection db, IDbTransaction tx, string[] names, CancellationToken token, Guid? ownJobId = null) =>
        (await db.QueryAsync<ProductExportTrackRecord>(new CommandDefinition(
            BuildTrackSelect(locked: true, excludeOwnJob: ownJobId.HasValue) + " WHERE p.dataset_name IN @Names;", new { Names = names, OwnJobId = ownJobId }, tx, cancellationToken: token))).ToArray();

    /// <summary>Checks evidence created by the trusted validator adapter, including exact artifact hashes.</summary>
    /// <param name="revisionExpression">Internal SQL expression identifying a candidate revision; never user input.</param>
    /// <param name="exchangeArtifactExpression">Optional exact exchange artifact selected for delivery; never user input.</param>
    internal static string VerifiedBathymetricValidationPredicate(string revisionExpression, string? exchangeArtifactExpression = null) => $$"""
        EXISTS (SELECT 1 FROM dbo.Job v
            JOIN dbo.ProductArtifact x ON x.product_revision_id = v.revision_id AND x.artifact_kind = 'ExchangeSet'
            JOIN dbo.ProductArtifact q ON q.product_revision_id = v.revision_id AND q.artifact_kind = 'ValidationReport'
            WHERE v.job_type = 11 AND v.state = 2 AND v.revision_id = {{revisionExpression}}
              {{(exchangeArtifactExpression is null ? "" : "AND x.product_artifact_id = " + exchangeArtifactExpression)}}
              AND JSON_VALUE(v.payload, '$.Registration.Metadata.IssueDate') IS NOT NULL
              AND CONVERT(varchar(64), x.sha256, 2) = JSON_VALUE(v.payload, '$.Registration.ExchangeSha256')
              AND CONVERT(varchar(64), q.sha256, 2) = JSON_VALUE(v.payload, '$.Registration.ReportSha256'))
        """;

    private static string BuildTrackSelect(bool locked = false, bool excludeOwnJob = false) => $$"""
        SELECT t.product_export_track_id AS Id, p.dataset_name AS DatasetName,
               t.product_specification AS ProductSpecification, t.export_engine AS Engine,
               t.state AS State, t.published_edition AS PublishedEdition, t.published_update AS PublishedUpdate,
               t.candidate_edition AS CandidateEdition, t.candidate_update AS CandidateUpdate,
               t.candidate_previous_state AS CandidatePreviousState, t.updated_at_utc AS UpdatedAtUtc,
               CONVERT(bit, CASE WHEN freeze.product_export_track_id IS NULL THEN 0 ELSE 1 END) AS IsManuallyFrozen,
               h.error_code AS ErrorCode, h.error_message AS ErrorMessage,
               CASE WHEN latest.edition_number = t.candidate_edition AND latest.update_number = t.candidate_update THEN latest.product_revision_id END AS LatestRevisionId,
               CONVERT(bit, CASE WHEN {{ActiveWorkPredicate(locked, excludeOwnJob ? "j.job_id <> @OwnJobId" : "1 = 1")}} THEN 1 ELSE 0 END) AS HasActiveWork,
               CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.Job j JOIN dbo.ProductRevision r ON r.product_revision_id = j.revision_id WHERE r.product_export_track_id = t.product_export_track_id AND j.job_type IN (2,3) AND j.state = 1 AND j.lease_expires_at_utc > TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')) THEN 1 ELSE 0 END) AS HasLiveExecutionLease,
               CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductArtifact a WHERE a.product_revision_id = latest.product_revision_id AND a.artifact_kind = 'ExchangeSet') THEN 1 ELSE 0 END) AS HasExchangeSet,
               CONVERT(bit, CASE WHEN t.product_specification = 'S102' AND {{VerifiedBathymetricValidationPredicate("latest.product_revision_id")}} THEN 1 ELSE 0 END) AS HasVerifiedBathymetricValidation,
               CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductDelivery d WHERE d.product_revision_id = latest.product_revision_id AND latest.edition_number = t.candidate_edition AND latest.update_number = t.candidate_update AND d.status <> 'NotDelivered') THEN 1 ELSE 0 END) AS HasProtectedDelivery,
               CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductDelivery d WHERE d.product_revision_id = latest.product_revision_id AND latest.edition_number = t.candidate_edition AND latest.update_number = t.candidate_update AND d.status <> 'NotDelivered' AND NOT (d.status = 'Rejected' AND t.state = 7)) THEN 1 ELSE 0 END) AS HasProtectedDiscardDelivery,
               CONVERT(bit, CASE WHEN confirmed.status = 'Delivered' THEN 1 ELSE 0 END) AS HasDeliveredEvidence,
               CONVERT(bit, CASE WHEN confirmed.status = 'Accepted' THEN 1 ELSE 0 END) AS HasAcceptedEvidence,
               confirmed.mode AS ConfirmedDeliveryMode,
               CASE WHEN t.state = 12 AND latest.edition_number = t.candidate_edition AND latest.update_number = t.candidate_update THEN
                   (SELECT TOP (1) cj.state FROM dbo.Job cj WHERE cj.job_type = 6 AND
                       (cj.revision_id = latest.product_revision_id OR cj.related_revision_id = latest.product_revision_id)
                    ORDER BY cj.created_at_utc DESC, cj.job_id DESC) END AS CatalogueJobState,
               (SELECT MAX(retired.edition_number) FROM dbo.ProductStateHistory retired
                WHERE retired.product_export_track_id = t.product_export_track_id
                  AND retired.error_code = 'ENC_PACKAGE_ACKNOWLEDGED') AS AcknowledgedEdition
        FROM dbo.ProductExportTrack t {{(locked ? "WITH (UPDLOCK, HOLDLOCK)" : "")}}
        INNER JOIN dbo.Product p ON p.product_id = t.product_id
        OUTER APPLY (SELECT TOP (1) r.product_revision_id, r.edition_number, r.update_number FROM dbo.ProductRevision r
            WHERE r.product_export_track_id = t.product_export_track_id
            ORDER BY r.created_at_utc DESC, r.product_revision_id DESC) latest
        OUTER APPLY (SELECT TOP (1) d.status, COALESCE(TRY_CONVERT(int, JSON_VALUE(j.payload, '$.Mode')), 0) AS mode
            FROM dbo.ProductDelivery d JOIN dbo.Job j ON j.job_id = d.job_id
            WHERE d.product_revision_id = latest.product_revision_id AND d.product_export_track_id = t.product_export_track_id
              AND latest.edition_number = t.candidate_edition AND latest.update_number = t.candidate_update
              AND d.status IN ('Delivered', 'Accepted')
            ORDER BY d.reserved_at_utc DESC, d.delivery_id DESC) confirmed
        LEFT JOIN dbo.ProductExportTrackFreezeHold freeze ON freeze.product_export_track_id = t.product_export_track_id
        OUTER APPLY (
            SELECT TOP 1 error_code, error_message
            FROM dbo.ProductStateHistory h
            WHERE h.product_export_track_id = t.product_export_track_id
            ORDER BY h.occurred_at_utc DESC, h.product_state_history_id DESC
        ) h
        """;

    private static readonly string TrackSelectBaseSql = BuildTrackSelect();
    private static readonly string TrackSelectSql = $"{TrackSelectBaseSql}\nWHERE p.dataset_name = @DatasetName AND t.product_specification = @ProductSpecification;";

    private static readonly string TrackSelectByIdSql = $"{TrackSelectBaseSql}\nWHERE t.product_export_track_id = @TrackId;";

    private sealed class CandidateCancellationState
    {
        public bool IsFrozen { get; set; }
        public ProductState State { get; set; }
        public ProductState? PreviousState { get; set; }
        public int? CandidateEdition { get; set; }
        public int? CandidateUpdate { get; set; }
    }
}
