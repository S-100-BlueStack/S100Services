using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.ValidationEmail;
using S100FC.ProductCatalogue;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using System.Data;
using System.Text.RegularExpressions;
using ProductCatalogueAPI.Services.Detection;

namespace TestProductCatalogueAPI;

/// <summary>Opt-in SQL Server tests execute repositories against a fresh database built exclusively from included migrations.</summary>
public sealed class DpcSqlTransactionTests
{
    /// <summary>All package read paths expose saved Pause and Resume without persisting Pause in the snapshot table.</summary>
    /// <returns>A task completing after the isolated database verifies all three package projections.</returns>
    [DpcSqlFact]
    public async Task PackageReadsProjectTheCurrentDeliveryPause() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var package = PendingPackage();
        Assert.True(await db.Packages.TryCreateAsync(package));
        Assert.False((await db.Packages.GetByIdAsync(package.Id))!.IsPaused);
        foreach (var paused in new[] { true, false }) {
            await db.ExecuteAsync("""
                UPDATE dbo.EncPackageControl SET is_paused = @Paused, paused_at_utc = @PausedAtUtc, updated_at_utc = @NowUtc
                WHERE source_dataset_name = @SourceDatasetName;
                IF @@ROWCOUNT = 0
                    INSERT dbo.EncPackageControl (source_dataset_name, is_paused, paused_at_utc, updated_at_utc)
                    VALUES (@SourceDatasetName, @Paused, @PausedAtUtc, @NowUtc);
                """, new { package.SourceDatasetName, Paused = paused, PausedAtUtc = paused ? package.DetectedAtUtc : (DateTime?)null, NowUtc = package.DetectedAtUtc });
            Assert.Equal(paused, (await db.Packages.GetByIdAsync(package.Id))!.IsPaused);
            foreach (var includeYaml in new[] { true, false }) {
                var projected = (await db.Packages.GetActiveAsync([package.SourceDatasetName], includeSourceYaml: includeYaml))[package.SourceDatasetName];
                Assert.Equal(paused, projected.IsPaused);
            }
        }
    }

    /// <summary>Build timestamps survive reads in UTC, including lightweight package status reads.</summary>
    [DpcSqlFact]
    public async Task PackageBuildTimePersistsIndependentlyOfDetectionTime() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var package = PendingPackage();
        package.BuiltAtUtc = package.DetectedAtUtc.AddMinutes(5);
        Assert.True(await db.Packages.TryCreateAsync(package));
        var byId = await db.Packages.GetByIdAsync(package.Id);
        var header = (await db.Packages.GetActiveAsync([package.SourceDatasetName], includeSourceYaml: false))[package.SourceDatasetName];
        Assert.Equal(package.BuiltAtUtc, byId!.BuiltAtUtc);
        Assert.Equal(DateTimeKind.Utc, byId.BuiltAtUtc!.Value.Kind);
        Assert.Equal(package.BuiltAtUtc, header.BuiltAtUtc);
        Assert.Equal(package.DetectedAtUtc, header.DetectedAtUtc);
    }

    /// <summary>Rebasing invalidates a pre-import cumulative attempt while preserving later retry gates.</summary>
    [DpcSqlFact]
    public async Task ImportBaselineRebasesReplayAndPreservesPostBaselineAttempts() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await db.Packages.MarkSnapshotAttemptAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8), DpcRunFixture.Utc(10));
        await db.Packages.MarkSnapshotAttemptAsync("101DK002", DpcRunFixture.Utc(9).AddMinutes(30), DpcRunFixture.Utc(10));
        await db.Packages.RebaseReplayAsync(DpcRunFixture.Utc(9));
        await db.Packages.RebaseReplayAsync(DpcRunFixture.Utc(9));
        var replay = await db.Packages.GetReplayBoundsAsync();
        var attempts = await db.Packages.GetSnapshotAttemptBoundsAsync();
        Assert.Equal(DpcRunFixture.Utc(9), replay[DpcRunFixture.Source]);
        Assert.Equal(DpcRunFixture.Utc(9).AddMinutes(30), replay["101DK002"]);
        Assert.False(attempts.ContainsKey(DpcRunFixture.Source));
        Assert.Equal(DpcRunFixture.Utc(10), attempts["101DK002"]);
        await db.Packages.RetireReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(9));
        Assert.False((await db.Packages.GetReplayBoundsAsync()).ContainsKey(DpcRunFixture.Source));
    }

    [DpcSqlFact]
    public async Task SnapshotAttemptPersistsAcrossRepositoryReadsWithoutRegressingEitherBound() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await db.Packages.MarkSnapshotAttemptAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8), DpcRunFixture.Utc(10));
        await db.Packages.MarkReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(7));
        await db.Packages.MarkSnapshotAttemptAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8), DpcRunFixture.Utc(9));
        Assert.Equal(DpcRunFixture.Utc(7), (await db.Packages.GetReplayBoundsAsync())[DpcRunFixture.Source]);
        var attempt = (await db.Packages.GetSnapshotAttemptBoundsAsync())[DpcRunFixture.Source];
        Assert.Equal(DpcRunFixture.Utc(10), attempt);
        Assert.Equal(DateTimeKind.Utc, attempt.Kind);
        await db.Packages.RetireReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8));
        Assert.Single(await db.Packages.GetSnapshotAttemptBoundsAsync());
        await db.Packages.RetireReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(7));
        Assert.Empty(await db.Packages.GetSnapshotAttemptBoundsAsync());
    }

    [DpcSqlFact]
    public async Task SnapshotCheckpointWriteFailureRollsBackTheReplayInsertAndBaselineUpdate() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await db.ExecuteAsync("""
            CREATE TRIGGER dbo.FailSnapshotCheckpoint ON dbo.EncPackageReplay AFTER UPDATE AS
            BEGIN
                IF EXISTS (SELECT 1 FROM inserted WHERE last_snapshot_attempt_utc IS NOT NULL)
                    THROW 51112, 'fixture checkpoint failure', 1;
            END;
            """);
        await Assert.ThrowsAsync<SqlException>(() => db.Packages.MarkSnapshotAttemptAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8), DpcRunFixture.Utc(10)));
        Assert.Empty(await db.Packages.GetReplayBoundsAsync());
        await db.Packages.MarkReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8));
        await Assert.ThrowsAsync<SqlException>(() => db.Packages.MarkSnapshotAttemptAsync(DpcRunFixture.Source, DpcRunFixture.Utc(7), DpcRunFixture.Utc(10)));
        Assert.Equal(DpcRunFixture.Utc(8), (await db.Packages.GetReplayBoundsAsync())[DpcRunFixture.Source]);
        Assert.Empty(await db.Packages.GetSnapshotAttemptBoundsAsync());
    }

    [DpcSqlFact]
    public async Task CreatingPendingPackageCommitsBothNonIdleMembersAndReplayBeforeAnyExport() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var s101 = await db.Workflows.GetOrCreateTrackAsync(DpcRunFixture.Source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 0, 0);
        var s57 = await db.Workflows.GetOrCreateTrackAsync(DpcRunFixture.S57, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 4, 0);
        var package = PendingPackage();
        Assert.True(await db.Packages.TryCreatePendingAsync(package));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE state = 8 AND candidate_previous_state = 1;"));
        Assert.Equal(package.ScanFromUtc, (await db.Packages.GetReplayBoundsAsync())[package.SourceDatasetName]);
        Assert.Contains(package.SourceDatasetName, await db.Packages.GetIncompleteSourceNamesAsync());
        await db.Workflows.BeginExportAsync(s101.Id, 1, 0, "fixture", DpcRunFixture.Utc(11));
        await db.Workflows.SetStateAsync(s101.Id, ProductState.ReadyForDistribution, "fixture", DpcRunFixture.Utc(11));
        Assert.Equal(ProductState.ChangesDetected, (await db.Workflows.GetTrackAsync(DpcRunFixture.S57, ProductSpecification.S57))!.State);
        await db.Workflows.BeginExportAsync(s57.Id, 5, 0, "fixture", DpcRunFixture.Utc(11));
        await db.Workflows.SetStateAsync(s57.Id, ProductState.ReadyForDistribution, "fixture", DpcRunFixture.Utc(11));
        Assert.Equal(EncPackageDiscardStatus.Discarded, (await db.Packages.TryDiscardForRefreshAsync(package.Id, DpcRunFixture.Utc(12))).Status);
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE state = 1 AND candidate_previous_state IS NULL;"));
    }

    [DpcSqlFact]
    public async Task FailureQueuingTheSecondMemberRollsBackSnapshotBothStatesHistoryAndReplay() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await db.Workflows.GetOrCreateTrackAsync(DpcRunFixture.Source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 0, 0);
        await db.Workflows.GetOrCreateTrackAsync(DpcRunFixture.S57, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 4, 0);
        await db.ExecuteAsync("""
            CREATE TRIGGER dbo.FailSecondQueue ON dbo.ProductExportTrack AFTER UPDATE AS
            IF EXISTS (SELECT 1 FROM inserted WHERE product_specification = 'S57' AND state = 8)
                THROW 51203, 'Injected paired queue failure', 1;
            """);
        await Assert.ThrowsAsync<SqlException>(() => db.Packages.TryCreatePendingAsync(PendingPackage()));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.EncPackage;"));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE state = 1 AND candidate_previous_state IS NULL;"));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 8;"));
        Assert.Empty(await db.Packages.GetReplayBoundsAsync());
    }

    private static EncPackage PendingPackage() => new() { Id = Guid.NewGuid(), SourceDatasetName = DpcRunFixture.Source,
        S57DatasetName = DpcRunFixture.S57, ScanFromUtc = DpcRunFixture.Utc(8), DetectedAtUtc = DpcRunFixture.Utc(10), DatasetYaml = "fixture shared snapshot", SummaryYaml = "fixture summary" };

    /// <summary>Both delivery modes complete SQL finalization and preserve Published-before-Idle history with DateTime parameters.</summary>
    /// <param name="simulation">Whether the exact deliveries and notices have simulated provenance.</param>
    /// <returns>Completion after verifying both tracks, ordered history, replay retention and idempotent retirement.</returns>
    [DpcSqlTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptanceFinalizesIndependentVersionsOnlyAfterBothExactDeliveries(bool simulation) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        if (simulation)
            await db.ExecuteAsync("UPDATE dbo.ProductIcEncDelivery SET is_simulation = 1;");
        // Keep notice provenance bound to each exact delivery in either workflow mode.
        async Task<IcEncAcknowledgementResult?> AcceptAsync(ProductSpecification specification) => await db.Acknowledgements.RecordAsync(
            new(specification == ProductSpecification.S101 ? DpcRunFixture.Source : DpcRunFixture.S57, specification,
                specification == ProductSpecification.S101 ? 1 : 5, 0, IcEncDecision.Accepted, "fixture acceptance",
                simulation ? IcEncAcknowledgementSource.Simulation : IcEncAcknowledgementSource.Email,
                SourceEventId: "fixture-" + specification,
                DeliveryId: specification == ProductSpecification.S101 ? seed.S101Delivery : seed.S57Delivery), DpcRunFixture.Utc(11), default);
        var first = await AcceptAsync(ProductSpecification.S101);
        Assert.NotNull(first);
        Assert.Equal(DpcRunFixture.Source, first.PackageName);
        Assert.False(first.ReadyForFinalization);
        Assert.Null(await db.Acknowledgements.GetPublicationAsync(seed.Package.Id, default));
        Assert.Empty(await db.Acknowledgements.GetPendingAsync(default));
        Assert.Null(await db.QueryAsync<int?>("SELECT COL_LENGTH('dbo.ProductExportTrack', 'error_code');"));

        var second = await AcceptAsync(ProductSpecification.S57);
        Assert.NotNull(second);
        if (simulation) {
            Assert.False(second.ReadyForFinalization);
            Assert.Empty(await db.Acknowledgements.GetPendingAsync(default));
            Assert.Null(await db.Acknowledgements.GetPublicationAsync(seed.Package.Id, default));
            Assert.Null(await db.Packages.GetByIdAsync(seed.Package.Id));
            Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductIcEncDelivery WHERE status = 'Accepted' AND is_simulation = 1;"));
            Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE state = 1 AND candidate_edition IS NULL;"));
            Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 13;"));
            return;
        }
        Assert.True(second.ReadyForFinalization);
        Assert.Equal(DpcRunFixture.Source, second.PackageName);
        var pending = Assert.Single(await db.Acknowledgements.GetPendingAsync(default));
        Assert.Equal(seed.Package.Id, pending.Id);
        Assert.Equal(DpcRunFixture.Source, pending.SourceDatasetName);
        var publication = await db.Acknowledgements.GetPublicationAsync(seed.Package.Id, default);
        Assert.NotNull(publication);
        Assert.Equal(1, publication.S101Edition);
        Assert.Equal(5, publication.S57Edition);
        await db.ExecuteAsync("""
            INSERT dbo.EncPackageControl (source_dataset_name, is_paused, paused_at_utc, updated_at_utc)
            VALUES (@Source, 1, @At, @At);
            """, new { At = DpcRunFixture.Utc(11), Source = DpcRunFixture.Source });
        var (queue, claim, sid) = await OpenReconciliationAsync(db);
        var workflow = new AcceptedEncPublicationWorkflow(queue, db.Acknowledgements, PublishedCatalogue(publication), TimeProvider.System);
        Assert.Equal(ScheduledJobState.Succeeded, (await workflow.CompleteAsync(claim.JobId, seed.Package.Id, claim.Lease, sid, default))?.State);
        Assert.Equal(ScheduledJobState.Succeeded, (await workflow.CompleteAsync(claim.JobId, seed.Package.Id, claim.Lease, sid, default))?.State);
        Assert.False(await db.QueryAsync<bool>("SELECT is_paused FROM dbo.EncPackageControl WHERE source_dataset_name = @Source;", new { Source = DpcRunFixture.Source }));

        Assert.Null(await db.Packages.GetByIdAsync(seed.Package.Id));
        var s101 = await db.Workflows.GetTrackAsync(DpcRunFixture.Source, ProductSpecification.S101);
        var s57 = await db.Workflows.GetTrackAsync(DpcRunFixture.S57, ProductSpecification.S57);
        Assert.Equal(1, s101!.PublishedEdition);
        Assert.Equal(5, s57!.PublishedEdition);
        Assert.Equal(ProductState.Idle, s101.State);
        Assert.Equal(ProductState.Idle, s57.State);
        Assert.Null(s101.CandidateEdition);
        Assert.Null(s57.CandidateEdition);
        Assert.Equal(2, await db.QueryAsync<int>("""
            SELECT COUNT(*) FROM dbo.ProductStateHistory published
            JOIN dbo.ProductStateHistory idle ON idle.product_export_track_id = published.product_export_track_id
            WHERE published.state = 13 AND idle.state = 1 AND idle.owner = 'ENC package finalization'
              AND idle.occurred_at_utc = DATEADD(microsecond, 1, published.occurred_at_utc);
            """));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 13;"));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductIcEncDelivery WHERE status = 'Accepted';"));
        Assert.Equal(seed.Package.DetectedAtUtc, (await db.Packages.GetReplayBoundsAsync())[DpcRunFixture.Source]);
    }

    [DpcSqlFact]
    public async Task RejectionOwnsItsDiagnosticInHistoryAndKeepsExactDeliveryEvidence() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        var result = await db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Rejected);
        Assert.NotNull(result);
        Assert.False(result.ReadyForFinalization);
        Assert.Empty(await db.Acknowledgements.GetPendingAsync(default));
        var track = await db.Workflows.GetTrackAsync(DpcRunFixture.Source, ProductSpecification.S101);
        Assert.Equal(ProductState.Rejected, track!.State);
        Assert.Equal("IC_ENC_REJECTED", track.ErrorCode);
        Assert.Equal("fixture rejection", track.ErrorMessage);
        Assert.Equal("Rejected", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery WHERE delivery_id = @Id", new { Id = seed.S101Delivery }));
        var duplicate = await db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Rejected);
        Assert.True(duplicate!.AlreadyRecorded);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 7;"));
    }

    [DpcSqlFact]
    public async Task AcknowledgementFailureRollsBackDeliveryTrackAndHistoryTogether() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        await db.ExecuteAsync("""
            CREATE TRIGGER dbo.FailDpcAcknowledgement ON dbo.ProductStateHistory AFTER INSERT AS
            IF EXISTS (SELECT 1 FROM inserted WHERE state = 7)
                THROW 51200, 'Injected acknowledgement history failure', 1;
            """);
        await Assert.ThrowsAsync<SqlException>(() => db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Rejected));
        Assert.Equal(ProductState.InTransit, (await db.Workflows.GetTrackAsync(DpcRunFixture.Source, ProductSpecification.S101))!.State);
        Assert.Equal("Delivered", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery WHERE delivery_id = @Id", new { Id = seed.S101Delivery }));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 7;"));
    }

    [DpcSqlFact]
    public async Task S128SuccessThenSqlFailureRetainsAcceptedStateAndRetriesIdempotently() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        await db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Accepted);
        await db.AcknowledgeAsync(seed, ProductSpecification.S57, IcEncDecision.Accepted);
        await db.ExecuteAsync("""
            CREATE TRIGGER dbo.FailDpcFinalization ON dbo.EncPackage AFTER DELETE AS
                THROW 51201, 'Injected finalization failure after both track updates', 1;
            """);
        var terminalHistoryBefore = await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state IN (13, 1);");
        var (queue, claim, sid) = await OpenReconciliationAsync(db);
        var plan = await db.Acknowledgements.GetPublicationAsync(seed.Package.Id, default);
        Assert.NotNull(plan);
        var workflow = new AcceptedEncPublicationWorkflow(queue, db.Acknowledgements, PublishedCatalogue(plan), TimeProvider.System);

        Assert.Null(await workflow.PrepareAsync(claim.JobId, seed.Package.Id, claim.Lease, sid + "0", default));
        var unavailable = new AcceptedEncPublicationWorkflow(queue, db.Acknowledgements,
            PublishedCatalogue(plan, published: false), TimeProvider.System);
        Assert.Null(await unavailable.CompleteAsync(claim.JobId, seed.Package.Id, claim.Lease, sid, default));
        Assert.Equal(plan.PackageId, (await workflow.PrepareAsync(claim.JobId, seed.Package.Id, claim.Lease, sid, default))?.PackageId);
        await Assert.ThrowsAsync<SqlException>(() => workflow.CompleteAsync(claim.JobId, seed.Package.Id, claim.Lease, sid, default));

        Assert.NotNull(await db.Packages.GetByIdAsync(seed.Package.Id));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE state = 12 AND candidate_edition IS NOT NULL;"));
        Assert.Equal(terminalHistoryBefore, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state IN (13, 1);"));
        Assert.Empty(await db.Packages.GetReplayBoundsAsync());
        await db.ExecuteAsync("DROP TRIGGER dbo.FailDpcFinalization;");
        Assert.NotNull(await workflow.CompleteAsync(claim.JobId, seed.Package.Id, claim.Lease, sid, default));
        Assert.Null(await db.Packages.GetByIdAsync(seed.Package.Id));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 13;"));
    }

    private static async Task<(ProductCatalogueAPI.Services.Scheduling.ScheduledJobRepository Queue, ClaimedJob Claim, string Sid)> OpenReconciliationAsync(DpcSqlDatabase db) {
        const string sid = "S-1-5-21-1-2-3-1001";
        var queue = db.CreateScheduledJobs();
        var claim = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.ReconcileAcceptedPackages), sid, default));
        return (queue, claim, sid);
    }

    private static IS128Catalogue PublishedCatalogue(AcceptedEncPublication plan, bool published = true) =>
        DpcProxy<IS128Catalogue>.Create((method, _) => method.Name == nameof(IS128Catalogue.ReadPublicationVersionsAsync)
            ? Task.FromResult<(ElectronicProductVersion?, ElectronicProductVersion?)>((
                new(plan.S101DatasetName, published ? plan.S101Edition : plan.S101BaseEdition, plan.S101Update),
                new(plan.S57DatasetName, published ? plan.S57Edition : plan.S57BaseEdition, plan.S57Update)))
            : throw new NotSupportedException(method.Name));

    [DpcSqlFact]
    public async Task ReplayRetirementAndSnapshotCreationCannotConsumeAConcurrentlyQueuedOlderBound() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await db.Packages.MarkReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(10));
        await db.Packages.MarkReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8));
        await db.Packages.RetireReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(10));
        Assert.Equal(DpcRunFixture.Utc(8), (await db.Packages.GetReplayBoundsAsync())[DpcRunFixture.Source]);
        var laterSnapshot = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = DpcRunFixture.Source,
            S57DatasetName = DpcRunFixture.S57, ScanFromUtc = DpcRunFixture.Utc(10), DetectedAtUtc = DpcRunFixture.Utc(12), DatasetYaml = "fixture", SummaryYaml = "fixture" };
        Assert.True(await db.Packages.TryCreateAsync(laterSnapshot));
        Assert.Equal(DpcRunFixture.Utc(8), (await db.Packages.GetReplayBoundsAsync())[DpcRunFixture.Source]);
        await db.Packages.RetireReplayAsync(DpcRunFixture.Source, DpcRunFixture.Utc(8));
        Assert.Empty(await db.Packages.GetReplayBoundsAsync());
    }

    [DpcSqlTheory]
    [InlineData("Sending", ProductState.ReadyForDistribution, false)]
    [InlineData("Delivered", ProductState.Error, false)]
    [InlineData("Uncertain", ProductState.Error, false)]
    [InlineData("Accepted", ProductState.ReadyForDistribution, false)]
    [InlineData("Rejected", ProductState.Error, false)]
    [InlineData("Rejected", ProductState.Rejected, false)]
    [InlineData("NotDelivered", ProductState.ReadyForDistribution, true)]
    public async Task PairedRefreshChecksBothMembersAndExactOutcomeBeforeAnyMutation(string status, ProductState state, bool allowed) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync(deliver: false);
        await db.InsertDeliveryAsync(seed.S57Track, seed.S57Revision, status);
        await db.Workflows.SetStateAsync(seed.S57Track, state, "fixture", DpcRunFixture.Utc(11));
        await db.Packages.MarkReplayAsync(DpcRunFixture.Source, seed.Package.ScanFromUtc);
        var historyCount = await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory;");
        Assert.Equal(allowed, await db.Packages.CanRefreshAsync(seed.Package.Id));

        var result = await db.Packages.TryDiscardForRefreshAsync(seed.Package.Id, DpcRunFixture.Utc(12));

        Assert.Equal(allowed ? EncPackageDiscardStatus.Discarded : EncPackageDiscardStatus.Conflict, result.Status);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductIcEncDelivery;"));
        var s101 = await db.Workflows.GetTrackAsync(DpcRunFixture.Source, ProductSpecification.S101);
        var s57 = await db.Workflows.GetTrackAsync(DpcRunFixture.S57, ProductSpecification.S57);
        Assert.Equal(allowed, s101!.CandidateEdition is null);
        Assert.Equal(allowed, s57!.CandidateEdition is null);
        if (!allowed) {
            Assert.Equal(historyCount, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory;"));
            Assert.NotNull(await db.Packages.GetByIdAsync(seed.Package.Id));
        }
        else {
            Assert.Null(await db.Packages.GetByIdAsync(seed.Package.Id));
            Assert.Equal(seed.Package.ScanFromUtc, (await db.Packages.GetReplayBoundsAsync())[DpcRunFixture.Source]);
        }
    }

    [DpcSqlTheory]
    [InlineData("NotDelivered", ProductState.ReadyForDistribution, true)]
    [InlineData("Rejected", ProductState.Rejected, true)]
    [InlineData("Rejected", ProductState.ReadyForDistribution, false)]
    [InlineData("Sending", ProductState.Error, false)]
    [InlineData("Delivered", ProductState.Error, false)]
    [InlineData("Uncertain", ProductState.Error, false)]
    [InlineData("Accepted", ProductState.Error, false)]
    public async Task IndividualDiscardUsesTheSameExactDeliveryEligibility(string status, ProductState state, bool allowed) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync(deliver: false);
        await db.InsertDeliveryAsync(seed.S101Track, seed.S101Revision, status);
        await db.Workflows.SetStateAsync(seed.S101Track, state, "fixture", DpcRunFixture.Utc(11));
        if (allowed) await db.Workflows.DiscardCandidateAsync(seed.S101Track, "fixture", DpcRunFixture.Utc(12));
        else await Assert.ThrowsAsync<InvalidOperationException>(() => db.Workflows.DiscardCandidateAsync(seed.S101Track, "fixture", DpcRunFixture.Utc(12)));
        Assert.Equal(allowed, (await db.Workflows.GetTrackAsync(DpcRunFixture.Source, ProductSpecification.S101))!.CandidateEdition is null);
        Assert.Equal(status, await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery;"));
    }

    [DpcSqlTheory]
    [InlineData(ProductState.Frozen, false)]
    [InlineData(ProductState.Exporting, false)]
    [InlineData(ProductState.Validating, false)]
    [InlineData(ProductState.InTransit, false)]
    [InlineData(ProductState.AcceptedForDistribution, false)]
    [InlineData(ProductState.ReadyForDistribution, true)]
    public async Task IneligibleSecondMemberCannotDiscardItsReadyCounterpart(ProductState state, bool freeze) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync(deliver: false);
        await db.Workflows.SetStateAsync(seed.S57Track, state, "fixture", DpcRunFixture.Utc(11));
        if (freeze) await db.Workflows.SetManualFreezeAsync(seed.S57Track, "fixture", DpcRunFixture.Utc(11));
        var result = await db.Packages.TryDiscardForRefreshAsync(seed.Package.Id, DpcRunFixture.Utc(12));
        Assert.Equal(EncPackageDiscardStatus.Conflict, result.Status);
        Assert.NotNull((await db.Workflows.GetTrackAsync(DpcRunFixture.Source, ProductSpecification.S101))!.CandidateEdition);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 14;"));
    }

    [DpcSqlFact]
    public async Task EarlierAcceptedDeliveryWithSameVersionDoesNotBlockTheLatestUnsentRevision() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync(deliver: false);
        var oldRevision = await db.Workflows.AddRevisionAsync(new(seed.S101Track, ExportRevisionType.NewEdition, 1, 0,
            "old yaml", "old summary", "fixture", DpcRunFixture.Utc(7)));
        await db.InsertDeliveryAsync(seed.S101Track, oldRevision, "Accepted");
        var result = await db.Packages.TryDiscardForRefreshAsync(seed.Package.Id, DpcRunFixture.Utc(12));
        Assert.Equal(EncPackageDiscardStatus.Discarded, result.Status);
        Assert.Equal("Accepted", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery;"));
        Assert.Equal(3, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductRevision;"));
    }

    [DpcSqlFact]
    public async Task ANewerUnacceptedRevisionCannotBeFinalizedUsingOlderAcceptanceWithTheSameVersion() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        await db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Accepted);
        await db.AcknowledgeAsync(seed, ProductSpecification.S57, IcEncDecision.Accepted);
        var publication = (await db.Acknowledgements.GetPublicationAsync(seed.Package.Id, default))!;
        await db.Workflows.AddRevisionAsync(new(seed.S101Track, ExportRevisionType.NewEdition, 1, 0,
            "newer yaml", "newer summary", "fixture", DpcRunFixture.Utc(11)));
        Assert.Null(await db.Acknowledgements.GetPublicationAsync(seed.Package.Id, default));
        Assert.Empty(await db.Acknowledgements.GetPendingAsync(default));
        var (queue, claim, sid) = await OpenReconciliationAsync(db);
        var workflow = new AcceptedEncPublicationWorkflow(queue, db.Acknowledgements, PublishedCatalogue(publication), TimeProvider.System);
        Assert.Null(await workflow.CompleteAsync(claim.JobId, seed.Package.Id, claim.Lease, sid, default));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE state = 12;"));
        Assert.NotNull(await db.Packages.GetByIdAsync(seed.Package.Id));
    }

    [DpcSqlFact]
    public async Task FailureAfterFirstMemberMutationRollsBackTheWholeDiscardAndItsReplay() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync(deliver: false);
        await db.ExecuteAsync("""
            CREATE TRIGGER dbo.FailDpcDiscard ON dbo.ProductExportTrack AFTER UPDATE AS
            IF EXISTS (SELECT 1 FROM inserted WHERE product_specification = 'S57' AND candidate_edition IS NULL)
                THROW 51202, 'Injected second member discard failure', 1;
            """);
        await Assert.ThrowsAsync<SqlException>(() => db.Packages.TryDiscardForRefreshAsync(seed.Package.Id, DpcRunFixture.Utc(12)));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE candidate_edition IS NOT NULL;"));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductStateHistory WHERE state = 14;"));
        Assert.NotNull(await db.Packages.GetByIdAsync(seed.Package.Id));
        Assert.Empty(await db.Packages.GetReplayBoundsAsync());
    }
}

/// <summary>Skips SQL tests unless an operator explicitly supplies a disposable-test server connection.</summary>
public sealed class DpcSqlFactAttribute : FactAttribute
{
    public DpcSqlFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DpcSqlDatabase.ConnectionVariable))) Skip = DpcSqlDatabase.SkipReason; }
}

/// <summary>Uses the same explicit SQL opt-in for each transactional outcome case.</summary>
public sealed class DpcSqlTheoryAttribute : TheoryAttribute
{
    public DpcSqlTheoryAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DpcSqlDatabase.ConnectionVariable))) Skip = DpcSqlDatabase.SkipReason; }
}

/// <summary>Creates and drops only its own unique database; never migrates or clears the supplied connection's database.</summary>
internal sealed class DpcSqlDatabase : IAsyncDisposable
{
    internal const string ConnectionVariable = "PRODUCTCATALOGUE_DPC_SQL_TEST_CONNECTION";
    internal const string SkipReason = "Set PRODUCTCATALOGUE_DPC_SQL_TEST_CONNECTION to an authorized test SQL Server (Initial Catalog=master); tests create and drop a unique database.";
    private readonly string _master;
    private readonly string _databaseName = "ProductCatalogue_DpcTests_" + Guid.NewGuid().ToString("N");
    private readonly string _connection;
    internal readonly ProductRepository Workflows;
    internal readonly EncPackageRepository Packages;
    internal readonly EncPackageAcknowledgementRepository Acknowledgements;
    internal readonly ProductCatalogueAPI.Services.ValidationEmail.ValidationEmailRepository Mailbox;
    private DpcSqlDatabase(string master) {
        var builder = new SqlConnectionStringBuilder(master);
        if (!string.Equals(builder.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DPC SQL tests require an explicitly authorized test server connection with Initial Catalog=master.");
        builder.ApplicationName = "ProductCatalogue DPC isolated regression tests";
        _master = builder.ConnectionString;
        builder.InitialCatalog = _databaseName;
        _connection = builder.ConnectionString;
        var factory = new Factory(_connection);
        Workflows = new(factory);
        Packages = new(factory);
        Acknowledgements = new(factory);
        Mailbox = new(factory, TimeProvider.System, new ProductCatalogueAPI.Services.ValidationEmail.Providers.IcEnc.IcEncReportParser());
    }
    internal ProductCatalogueAPI.Services.Scheduling.ScheduledJobRepository CreateScheduledJobs(bool automaticSimulation = false, bool bathymetricProducer = false) =>
        new(new Factory(_connection), Microsoft.Extensions.Options.Options.Create(
            new ProductCatalogueAPI.Services.Scheduling.ScheduledJobOptions { MailboxExecutionEnabled = true, MaintenanceExecutionEnabled = true, AutomaticSimulationPublicationEnabled = automaticSimulation, BathymetricProducerEnabled = bathymetricProducer }));

    internal ProductCatalogueAPI.Services.Artifacts.ProductArtifactQuery CreateArtifactQuery() => new(new Factory(_connection));

    internal EncPackageRepository CreateEncPackageRepository() => Packages;

    internal DbConnectionFactory ConnectionFactory => new Factory(_connection);
    internal ProductExternalExportRepository CreateExternalExports() => new(new Factory(_connection));

    internal ProductCatalogueAPI.Services.Distribution.IcEncDeliveryRepository CreateDeliveryRepository() => new(new Factory(_connection));

    internal ServiceProvider BuildDeliveryHistoryOptions(IConfiguration configuration) {
        var services = new ServiceCollection();
        services.AddSingleton<DbConnectionFactory>(new Factory(_connection));
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<ProductIcEncDeliveryHistoryRepository>>(
            NullLogger<ProductIcEncDeliveryHistoryRepository>.Instance);
        services.AddOptions<SendToIcEncOptions>().Bind(configuration.GetSection(SendToIcEncOptions.SectionName));
        services.AddOptions<ValidationEmailOptions>().Configure(value => configuration.GetSection(ValidationEmailOptions.SectionName).Bind(value));
        services.AddTransient<ProductIcEncDeliveryHistoryRepository>();
        return services.BuildServiceProvider();
    }

    internal static async Task<DpcSqlDatabase> CreateAsync() {
        var db = new DpcSqlDatabase(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        using (var connection = new SqlConnection(db._master))
            await connection.ExecuteAsync($"CREATE DATABASE [{db._databaseName}];");
        try {
            var directory = Path.Combine(AppContext.BaseDirectory, "DpcMigrations");
            await db.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(directory, "Create-All-Tables.sql")));
            return db;
        }
        catch { await db.DisposeAsync(); throw; }
    }
    internal Task ExecuteAsync(string sql, object? parameters = null) => ExecuteCoreAsync(sql, parameters);
    private async Task ExecuteCoreAsync(string sql, object? parameters) { using var connection = new SqlConnection(_connection); await connection.ExecuteAsync(sql, parameters); }
    internal async Task<T> QueryAsync<T>(string sql, object? parameters = null) { using var connection = new SqlConnection(_connection); return await connection.QuerySingleAsync<T>(sql, parameters); }
    internal async Task<Guid> InsertDeliveryAsync(Guid track, Guid revision, string status) {
        var id = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT dbo.ProductIcEncDelivery(delivery_id, product_export_track_id, product_revision_id, job_id, status, reserved_at_utc)
            VALUES(@Id, @Track, @Revision, 'fixture', @Status, @Now);
            """, new { Id = id, Track = track, Revision = revision, Status = status, Now = DpcRunFixture.Utc(10) });
        return id;
    }
    internal async Task<Seed> SeedAsync(bool deliver = true) {
        var package = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = DpcRunFixture.Source,
            S57DatasetName = DpcRunFixture.S57, ScanFromUtc = DpcRunFixture.Utc(8), DetectedAtUtc = DpcRunFixture.Utc(10), DatasetYaml = "CellName: 101DK001.000", SummaryYaml = "fixture summary" };
        Assert.True(await Packages.TryCreateAsync(package));
        var s101 = await CandidateAsync(DpcRunFixture.Source, ProductSpecification.S101, 0);
        var s57 = await CandidateAsync(DpcRunFixture.S57, ProductSpecification.S57, 4);
        Guid? delivery101 = null, delivery57 = null;
        if (deliver) {
            foreach (var member in new[] { s101, s57 }) {
                await ExecuteAsync("""
                    DECLARE @Job uniqueidentifier = NEWID();
                    DECLARE @At datetimeoffset(7) = TODATETIMEOFFSET(@Observation, '+00:00');
                    INSERT dbo.ScheduledJob(job_id, operation_id, job_type, state, created_at_utc, available_at_utc, finished_at_utc, scan_through_utc, attempt, max_attempts)
                    VALUES (@Job, NEWID(), 2, 2, @At, @At, @At, @At, 1, 2);
                    INSERT dbo.ScheduledEncMember(export_job_id, package_id, track_id, revision_id, published_edition,
                        published_update, edition, update_number, workflow_version)
                    SELECT @Job, @Package, @Track, @Revision, published_edition, published_update,
                        candidate_edition, candidate_update, row_version FROM dbo.ProductExportTrack WHERE product_export_track_id = @Track;
                    """, new { member.Track, member.Revision, Package = package.Id, Observation = package.DetectedAtUtc });
            }
            // Seed persisted receipt evidence directly: active package members cannot
            // use singular ReserveAsync, and these tests do not exercise transport/ZIP preflight.
            delivery101 = await InsertDeliveryAsync(s101.Track, s101.Revision, "Delivered");
            delivery57 = await InsertDeliveryAsync(s57.Track, s57.Revision, "Delivered");
            await Workflows.SetStateAsync(s101.Track, ProductState.InTransit, "fixture", DpcRunFixture.Utc(10));
            await Workflows.SetStateAsync(s57.Track, ProductState.InTransit, "fixture", DpcRunFixture.Utc(10));
        }
        return new(package, s101.Track, s57.Track, s101.Revision, s57.Revision, delivery101, delivery57);
    }
    private async Task<(Guid Track, Guid Revision)> CandidateAsync(string name, ProductSpecification spec, int publishedEdition) {
        var track = await Workflows.GetOrCreateTrackAsync(name, spec, ExportEngineKind.IsoIec8211, publishedEdition, 0);
        // GetOrCreateTrackAsync records its initial Idle history with the system clock.
        // Normalize that fixture-only row before adding deterministic workflow events.
        await ExecuteAsync("UPDATE dbo.ProductStateHistory SET occurred_at_utc = @At WHERE product_export_track_id = @TrackId AND state = 1;",
            new { At = DpcRunFixture.Utc(7), TrackId = track.Id });
        await Workflows.BeginExportAsync(track.Id, publishedEdition + 1, 0, "fixture", DpcRunFixture.Utc(10));
        var revision = await Workflows.AddRevisionAsync(new(track.Id, ExportRevisionType.NewEdition, publishedEdition + 1, 0, "CellName: 101DK001.000", "fixture summary", "fixture", DpcRunFixture.Utc(10)));
        foreach (var kind in new[] { ProductArtifactKind.ExchangeSet, ProductArtifactKind.CompilerIndex, ProductArtifactKind.CatalogueSignature, ProductArtifactKind.ValidationDiagnostic })
            await Workflows.AddArtifactAsync(new(track.Id, revision, kind, "fixture.bin", "application/octet-stream", "fixture"u8.ToArray(), DpcRunFixture.Utc(10)));
        await Workflows.SetStateAsync(track.Id, ProductState.ReadyForDistribution, "fixture", DpcRunFixture.Utc(10));
        return (track.Id, revision);
    }
    internal Task<IcEncAcknowledgementResult?> AcknowledgeAsync(Seed seed, ProductSpecification spec, IcEncDecision decision) => Acknowledgements.RecordAsync(
        new(spec == ProductSpecification.S101 ? DpcRunFixture.Source : DpcRunFixture.S57, spec, spec == ProductSpecification.S101 ? 1 : 5, 0, decision,
            "fixture notice", IcEncAcknowledgementSource.Email, SourceEventId: "fixture-" + spec, Reason: decision == IcEncDecision.Rejected ? "fixture rejection" : null,
            DeliveryId: spec == ProductSpecification.S101 ? seed.S101Delivery : seed.S57Delivery), DpcRunFixture.Utc(11), default);
    internal sealed record Seed(EncPackage Package, Guid S101Track, Guid S57Track, Guid S101Revision, Guid S57Revision, Guid? S101Delivery, Guid? S57Delivery);
    private sealed class Factory(string connection) : DbConnectionFactory(new ConfigurationBuilder().Build()) { public override IDbConnection Create() => new SqlConnection(connection); }
    public async ValueTask DisposeAsync() {
        // The generated identifier contains only a fixed prefix and a GUID; caller input cannot enter DDL identifiers.
        using var connection = new SqlConnection(_master);
        await connection.ExecuteAsync($"IF DB_ID('{_databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}]; END;");
    }
}
