using ProductCatalogueAPI.Contracts;
using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Artifacts;
using ProductCatalogueAPI.Services.PackageManagement;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.Detection;
using ProductCatalogueAPI.Services.Scheduling;
using S100FC.ProductCatalogue;
using static ProductCatalogue.Contracts.ScheduledJobType;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercise the actual Dapper transactions in a newly created disposable database with no live providers.</summary>
public sealed class PackageWorkflowSqlTests
{
    private const string Dataset = "102DK00TEST";
    private const string Source = "101DK005AALBG";
    private const string Peer = "DK5AALBG";
    private const string Sid = "S-1-5-21-1-2-3-1001";

    [DpcSqlFact]
    public async Task EmptyDatabaseBootstrapsAllMembershipsAndRecordsObservationOnce() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var context = new Fixture(db);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Package"));
        Assert.Equal(0, await context.Sync());
        var enc = await context.Get(Source);
        var incomplete = await context.Get("101DKNEW");
        var surface = await context.Get(Dataset);
        Assert.Equal(2, enc.Products.Length);
        Assert.Single(incomplete.Products);
        Assert.Single(surface.Products);
        Assert.Equal(LifecycleStatus.Idle, enc.Status);
        Assert.Equal(LifecycleStatus.Idle, surface.Status);
        Assert.Equal(3, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Package"));
        Assert.Equal(4, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Product"));
        Assert.Equal(4, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.PackageHistory WHERE operation='CatalogueObserved'"));
        Assert.Equal(0, await context.Sync());
        Assert.Equal(enc.PackageId, (await context.Get(Source)).PackageId);
        Assert.Equal(4, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.PackageHistory WHERE operation='CatalogueObserved'"));
    }

    [DpcSqlFact]
    public async Task IdleMembershipPersistsAndHeldPackageCannotMoveAnActivePeer() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var context = new Fixture(db);
        var first = await context.Initialize(Source);
        Assert.Equal(LifecycleStatus.Idle, first.Status);
        Assert.Equal(2, first.Products.Length);
        Assert.All(first.Products, m => Assert.Null(m.CurrentCandidate));
        Assert.Equal(first.PackageId, (await context.Initialize(Source)).PackageId);
        await context.Apply(first, PackageAction.Hold);
        await Assert.ThrowsAsync<WorkflowConflict>(() => context.Apply(first, PackageAction.Hold));
        context.Moved = true;
        Assert.True(await context.Sync() > 0);
        var held = await context.Get(Source);
        Assert.True(held.Held && held.CatalogueConflict);
        Assert.Equal(2, held.Products.Length);
        await context.Apply(held, PackageAction.Release);
        Assert.Equal(0, await context.Sync());
        Assert.Single((await context.Get(Source)).Products);
        Assert.Equal(first.Products.Single(x => x.DatasetName == Peer).ProductId, (await context.Get("101DKNEW")).Products.Single(x => x.DatasetName == Peer).ProductId);
    }

    [DpcSqlFact]
    public async Task DetectorReceiptIsAtomicAndProductionRequiresAnObservation() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var context = new Fixture(db);
        var p = await context.Initialize(Dataset);
        Assert.Equal([PackageAction.Hold], p.AvailableActions);
        var claim = await context.Baseline();
        Assert.Equal(ScheduledJobState.Succeeded, (await context.Receipts.CompleteAsync(claim.JobId, new(claim.Lease, BathymetricChanges: []), Sid, default)).State);
        await Assert.ThrowsAsync<WorkflowConflict>(() => context.Receipts.CompleteAsync(claim.JobId, new(claim.Lease, BathymetricChanges: [Dataset]), Sid, default));
        p = await context.Get(Dataset);
        Assert.Equal([PackageAction.Hold], p.AvailableActions);
        Assert.Equal(LifecycleStatus.Idle, p.Status);
        Assert.Null(await context.Jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ExportBathymetricSurface), Sid, default));
        await context.Apply(p, PackageAction.Hold);
        await context.Scan();
        p = await context.Get(Dataset);
        Assert.True(p.Held && p.HasPendingObservation);
        Assert.Equal(LifecycleStatus.ChangesDetected, p.Status);
        await context.Apply(p, PackageAction.Release);
        await context.Produce();
        var ready = await context.Get(Dataset);
        var original = Assert.Single(ready.Products).CurrentCandidate!;
        Assert.True(original.ValidationPassed);
        await context.Apply(ready, PackageAction.Discard);
        await context.Produce();
        var history = await context.Packages.GetHistoryAsync(Dataset, default);
        Assert.Equal(2, history!.Candidates.Length);
        Assert.Single(history.Candidates, c => c.CandidateId == original.CandidateId && c.Outcome == CandidateOutcome.Discarded);
        Assert.Single(history.Candidates, c => c.Outcome == null && c.CandidateId != original.CandidateId && c.Edition == original.Edition);
        Assert.Equal(4, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.CandidateArtifact"));
    }

    /// <summary>Only Development may admit a dry-run, and concurrent requests compete under the same workflow lock.</summary>
    [DpcSqlFact]
    public async Task ConcurrentDevelopmentDryRunsReserveOnlyOneJob() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var context = new Fixture(db);
        await context.Initialize(Dataset);
        await context.Baseline();
        context.EnvironmentName = "Production";
        await Assert.ThrowsAsync<WorkflowConflict>(() => context.Packages.DryRunAsync(Dataset, Sid, default));
        Assert.Null(await context.Jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ExportBathymetricSurface), Sid, default));
        context.EnvironmentName = "Development";
        async Task<Guid?> TryExport() {
            try { return await context.Packages.DryRunAsync(Dataset, Sid, default); }
            catch (WorkflowConflict) { return null; }
        }
        var results = await Task.WhenAll(TryExport(), TryExport());
        Assert.Single(results, id => id.HasValue);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.Job WHERE job_type=@type AND finished_at_utc IS NULL", new { type = ExportBathymetricSurface }));
    }

    [DpcSqlFact]
    public async Task SimulatedCompletionIsIdempotentAndDoesNotAdvanceTheCatalogue() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var context = new Fixture(db);
        var p = await context.Initialize(Dataset);
        await context.Baseline();
        await context.Produce();
        var observed = await context.Get(Dataset);
        context.CurrentValue.Mode = SendToIcEncMode.Disabled;
        await Assert.ThrowsAsync<WorkflowConflict>(() => context.Apply(observed, PackageAction.Publish));
        context.CurrentValue.Mode = SendToIcEncMode.Simulation;
        await context.Send();
        var registration = await context.Claim(CatalogueDataset);
        var receipt = await context.Receipts.CompleteAsync(registration.JobId, new(registration.Lease), Sid, default);
        Assert.Equal(receipt, await context.Receipts.CompleteAsync(registration.JobId, new(registration.Lease), Sid, default));
        var after = await context.Get(Dataset);
        Assert.Equal(p.PackageId, after.PackageId);
        Assert.Equal(LifecycleStatus.Idle, after.Status);
        Assert.Equal(0, after.Products[0].PublishedEdition);
        Assert.Null(after.Products[0].CurrentCandidate);
        Assert.Equal(CandidateOutcome.Simulated, Assert.Single((await context.Packages.GetHistoryAsync(Dataset, default))!.Candidates).Outcome);
        Assert.Equal(0, context.MarkerReads);
    }

    [DpcSqlFact]
    public async Task LostLiveReceiptReusesExactEvidenceAndPreservesNewerObservations() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var context = new Fixture(db);
        context.CurrentValue.Mode = SendToIcEncMode.Live;
        await context.Initialize(Dataset);
        await context.Baseline();
        await context.Produce();
        var transfer = await context.Send();
        await context.Apply(await context.Get(Dataset), PackageAction.Acknowledge, new(transfer.DeliveryId, transfer.Edition, 0, DeliveryDecision.Accepted, "NOTICE-1", null));
        var registration = await context.Claim(CatalogueDataset);
        await context.Scan();
        context.Edition = 1;
        await db.ExecuteAsync("UPDATE dbo.JobReceipt SET expires_at_utc=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE lease_id=@LeaseId", registration.Lease);
        Assert.True(await context.Completion.RecoverExpiredAsync(default));
        await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc=SYSUTCDATETIME() WHERE job_id=@JobId", new { registration.JobId });
        var retry = await context.Claim(CatalogueDataset);
        Assert.Equal(registration.JobId, retry.JobId);
        Assert.NotEqual(registration.Lease, retry.Lease);
        await Assert.ThrowsAsync<WorkflowConflict>(() => context.Receipts.CompleteAsync(registration.JobId, new(registration.Lease), Sid, default));
        await Assert.ThrowsAsync<WorkflowConflict>(() => context.Receipts.CompleteAsync(retry.JobId, new(retry.Lease), Sid, default));
        context.Marker = transfer.CandidateId;
        await context.Receipts.CompleteAsync(retry.JobId, new(retry.Lease), Sid, default);
        var p = await context.Get(Dataset);
        Assert.True(p.HasPendingObservation);
        Assert.Equal(1, p.Products[0].PublishedEdition);
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.CandidateDelivery"));
    }

    [DpcSqlFact]
    public async Task LostHandoffRequiresIndependentReconciliation() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        await c.Initialize(Dataset);
        await c.Baseline();
        await c.Produce();
        await c.Apply(await c.Get(Dataset), PackageAction.Publish);
        var job = await c.Claim(PublishBathymetricSurface);
        var plan = await c.Jobs.VerifyAsync(job.JobId, new(job.Lease, Prepare: true), Sid, default);
        await Assert.ThrowsAsync<WorkflowConflict>(() => c.Jobs.VerifyAsync(job.JobId, new(job.Lease, Prepare: true), Sid, default));
        var delivery = Assert.Single(plan.Publication!);
        await c.Completion.FailAsync(job.JobId, new(job.Lease, JobFailureCode.TransferUncertain), Sid, default);
        Assert.Empty((await c.Get(Dataset)).AvailableActions);
        await Assert.ThrowsAsync<WorkflowConflict>(() => c.Distribution.ReconcileAsync(job.JobId, delivery.DeliveryId, new(true, true, "proof"), Sid, default));
        for (var i = 0; i < 2; i++) Assert.True(await c.Distribution.ReconcileAsync(job.JobId, delivery.DeliveryId, new(false, true, "proof"), Sid, default));
        Assert.Contains(PackageAction.Publish, (await c.Get(Dataset)).AvailableActions);
    }

    /// <summary>Drive shared compiler admission, exact validation and whole-package rejection through real SQL.</summary>
    [DpcSqlFact]
    public async Task SharedSnapshotAndMixedRejectionRequireNewSourceEdits() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        c.CurrentValue.Mode = SendToIcEncMode.Live;
        var p = await c.Initialize(Source);
        await c.Packages.DryRunAsync(Source, Sid, default);
        await BuildSnapshot(c);
        var first = await c.Claim(ExportDataset);
        var second = await c.Claim(ExportDataset);
        Assert.Equal(first.EncMember!.SnapshotId, second.EncMember!.SnapshotId);
        Assert.NotEqual(first.EncMember.CandidateId, second.EncMember.CandidateId);
        foreach (var job in new[] { first, second }) {
            var bytes = await c.Artifacts.GetJobInputAsync(job.JobId, new(job.Lease), Sid, default);
            Assert.Equal($"CellName: {Source}.000", System.Text.Encoding.Unicode.GetString(bytes));
            await Compile(c, job);
        }
        var validate = await c.Claim(ValidateDataset);
        Assert.Equal("S101", validate.EncMember!.Specification);
        Assert.Null(await c.Jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ValidateDataset), Sid, default));
        await c.Completion.FailAsync(validate.JobId, new(validate.Lease, JobFailureCode.ExecutionNotImplemented), Sid, default);
        var error = await c.Get(Source);
        Assert.Contains(PackageAction.Validate, error.AvailableActions);
        await c.Apply(error, PackageAction.Validate);
        var retry = await c.Claim(ValidateDataset);
        Assert.Equal(validate.EncMember, retry.EncMember);
        var diagnostics = new FormFileCollection { Part("ValidationDiagnostic", $"{Source}-validation-summary.json", "{\"numCritical\":0}"u8.ToArray()) };
        await Assert.ThrowsAsync<InvalidDataException>(() => c.Upload(retry.JobId, retry.Lease, Sid, false, diagnostics, default));
        await c.Upload(retry.JobId, retry.Lease, Sid, true, diagnostics, default);
        await c.Apply(await c.Get(Source), PackageAction.Publish);
        var send = await c.Claim(PublishDataset);
        var transfers = (await c.Jobs.VerifyAsync(send.JobId, new(send.Lease, Prepare: true), Sid, default)).Publication!;
        Assert.Equal(2, transfers.Length);
        await c.Receipts.CompleteAsync(send.JobId, new(send.Lease, Transfers: transfers.Select(x => new PublicationOutcome(x.DeliveryId, true)).ToArray()), Sid, default);
        var rejected = transfers.Single(t => t.DatasetName == Peer);
        var accepted = transfers.Single(t => t.DatasetName == Source);
        await c.Apply(await c.Get(Source), PackageAction.Acknowledge, new(rejected.DeliveryId, rejected.Edition, rejected.Update, DeliveryDecision.Rejected, "ref-peer", null));
        var unresolved = await c.Get(Source);
        await Assert.ThrowsAsync<WorkflowConflict>(() => c.Apply(unresolved, PackageAction.Acknowledge));
        Assert.Equal(LifecycleStatus.InTransit, (await c.Get(Source)).Status);
        await c.ScanEnc(addEdit: true); // The edit during distribution must remain visible after closure.
        await c.Apply(await c.Get(Source), PackageAction.Acknowledge, new(accepted.DeliveryId, accepted.Edition, accepted.Update, DeliveryDecision.Accepted, "ref-source", null));
        Assert.Equal(LifecycleStatus.Rejected, (await c.Get(Source)).Status);
        await c.Apply(await c.Get(Source), PackageAction.Acknowledge);
        var closed = await c.Get(Source);
        Assert.Equal(LifecycleStatus.Idle, closed.Status);
        Assert.All(closed.Products, member => Assert.Null(member.CurrentCandidate));
        Assert.DoesNotContain("Export", closed.AvailableActions.Select(a => a.ToString()));
        Assert.Null(await c.Jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), CatalogueDataset), Sid, default));
        var old = Assert.Single((await c.Packages.GetHistoryAsync(Source, default))!.Candidates);
        Assert.Equal(CandidateOutcome.PackageRejected, old.Outcome);
        Assert.Equal(DeliveryDecision.Accepted, Assert.Single(old.Deliveries).Decision);
        Assert.Equal(CandidateOutcome.Rejected, Assert.Single((await c.Packages.GetHistoryAsync(Peer, default))!.Candidates).Outcome);
        Assert.True(await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.CandidateArtifact") >= 4);
        await c.ScanEnc();
        await BuildSnapshot(c);
        var candidates = (await c.Get(Source)).Products.Select(x => x.CurrentCandidate!).ToArray();
        Assert.All(candidates, x => Assert.NotEqual(old.CandidateId, x.CandidateId));
        Assert.Equal(5, candidates.Single(x => x.ProductId == old.ProductId).Edition);
        Assert.Equal(9, candidates.Single(x => x.ProductId != old.ProductId).Edition);
        Assert.Single(candidates.Select(x => x.SnapshotId).Distinct());
        Assert.Equal(3, (await c.Get(Source)).Products.Single(x => x.DatasetName == Source).PublishedEdition);
    }

    /// <summary>Repeated scans, hold, export, validation, simulation, and recovery after a new API instance.</summary>
    [DpcSqlFact]
    public async Task ScanCutoffSurvivesLocksSimulationAndRestart() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        await c.Initialize(Source);
        var observation = await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        var first = await c.Get(Source);
        Assert.All(first.Products, p => Assert.Equal(observation.ThroughUtc, p.CurrentCandidate!.SourceThroughUtc.UtcDateTime));
        Assert.Equal(observation.ThroughUtc, (await Cutoff(db)).UtcDateTime);
        Assert.DoesNotContain((await c.ScanEnc(addEdit: true)).Windows, w => w.DatasetName == Source);
        foreach (var i in Enumerable.Range(0, 2)) await Compile(c, await c.Claim(ExportDataset));
        Assert.DoesNotContain((await c.ScanEnc(addEdit: true)).Windows, w => w.DatasetName == Source);
        await Validate(c);
        await c.Apply(await c.Get(Source), PackageAction.Hold);
        Assert.DoesNotContain((await c.ScanEnc(addEdit: true)).Windows, w => w.DatasetName == Source);
        await c.Apply(await c.Get(Source), PackageAction.Release);
        var replay = await c.ScanEnc();
        Assert.Equal(observation.ThroughUtc, Assert.Single(replay.Windows, w => w.DatasetName == Source).AfterUtc);
        await BuildSnapshot(c);
        var replacement = await c.Get(Source);
        foreach (var product in replacement.Products) {
            Assert.NotEqual(first.Products.Single(x => x.ProductId == product.ProductId).CurrentCandidate!.CandidateId, product.CurrentCandidate!.CandidateId);
            Assert.Equal(replay.ThroughUtc, product.CurrentCandidate.SourceThroughUtc.UtcDateTime);
        }
        await ProduceEnc(c);
        await c.ScanEnc();
        Assert.Equal(LifecycleStatus.ReadyForDistribution, (await c.Get(Source)).Status);
        await SendEnc(c);
        var registration = await c.Claim(CatalogueDataset);
        var receipt = await c.Receipts.CompleteAsync(registration.JobId, new(registration.Lease), Sid, default);
        Assert.Equal(receipt, await c.Receipts.CompleteAsync(registration.JobId, new(registration.Lease), Sid, default));
        Assert.Equal(LifecycleStatus.Idle, (await c.Get(Source)).Status);
        Assert.Equal(replay.ThroughUtc, (await Cutoff(db)).UtcDateTime);
        c = new Fixture(db, c.EncArchive);
        await c.ScanEnc();
        Assert.Equal(LifecycleStatus.Idle, (await c.Get(Source)).Status);
        Assert.Equal(0, c.MarkerReads);
        Assert.Equal(3, (await c.Get(Source)).Products.Single(x => x.DatasetName == Source).PublishedEdition);
        c.CurrentValue.Mode = SendToIcEncMode.Live;
        var liveReplay = await c.ScanEnc();
        Assert.True(Assert.Single(liveReplay.Windows, w => w.DatasetName == Source).ReplayUnpublished);
        await BuildSnapshot(c);
        Assert.Equal(LifecycleStatus.Exporting, (await c.Get(Source)).Status);
    }

    /// <summary>Both rejected candidates close; an unchanged source does not initiate another export.</summary>
    [DpcSqlFact]
    public async Task BothRejectedRemainIdleUntilNewObservation() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        c.CurrentValue.Mode = SendToIcEncMode.Live;
        await c.Initialize(Source);
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        await ProduceEnc(c);
        foreach (var transfer in await SendEnc(c))
            await c.Apply(await c.Get(Source), PackageAction.Acknowledge, new(transfer.DeliveryId, transfer.Edition, transfer.Update, DeliveryDecision.Rejected, "reject-" + transfer.DatasetName, null));
        await c.Apply(await c.Get(Source), PackageAction.Acknowledge);
        await c.ScanEnc();
        Assert.Equal(LifecycleStatus.Idle, (await c.Get(Source)).Status);
        Assert.Null(await c.Jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ExportDataset), Sid, default));
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        Assert.All((await c.Get(Source)).Products, p => Assert.NotNull(p.CurrentCandidate));
    }

    /// <summary>A newer relevant edit rebuilds both products after compiler or technical validation failure.</summary>
    [DpcSqlFact]
    public async Task FailedMembersAreRebuiltTogetherOnlyForNewEdits() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        await c.Initialize(Source);
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        var first = await c.Get(Source);
        var memberJobs = new[] { await c.Claim(ExportDataset), await c.Claim(ExportDataset) };
        var failed = memberJobs.Single(j => j.EncMember!.Specification == "S101");
        var peer = memberJobs.Single(j => j.EncMember!.Specification == "S57");
        await c.Completion.FailAsync(failed.JobId, new(failed.Lease, JobFailureCode.ProductionFailed), Sid, default);
        await Compile(c, peer);
        var error = await c.Get(Source);
        Assert.Equal(LifecycleStatus.Error, error.Status);
        Assert.Equal(LifecycleStatus.Error, error.Products.Single(x => x.DatasetName == Source).Status);
        Assert.Equal(LifecycleStatus.ReadyForDistribution, error.Products.Single(x => x.DatasetName == Peer).Status);
        Assert.Equal([PackageAction.Hold, PackageAction.Discard], error.AvailableActions);
        await c.ScanEnc();
        Assert.Null(await c.Jobs.ClaimAsync(new(Guid.NewGuid(), Guid.NewGuid(), ExportDataset), Sid, default));
        Assert.Equal(error.Products.Select(p => p.CurrentCandidate!.CandidateId),
            (await c.Get(Source)).Products.Select(p => p.CurrentCandidate!.CandidateId));
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        var rebuilt = await c.Get(Source);
        var snapshot = Assert.Single(rebuilt.Products.Select(p => p.CurrentCandidate!.SnapshotId).Distinct());
        Assert.NotNull(snapshot);
        foreach (var p in rebuilt.Products) {
            var original = first.Products.Single(x => x.ProductId == p.ProductId).CurrentCandidate!;
            Assert.NotEqual(original.CandidateId, p.CurrentCandidate!.CandidateId);
            Assert.NotEqual(original.SnapshotId, snapshot);
        }
        await ProduceEnc(c, passed: false);
        Assert.Equal(LifecycleStatus.Error, (await c.Get(Source)).Status);
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        Assert.Equal(LifecycleStatus.Exporting, (await c.Get(Source)).Status);
    }

    /// <summary>Uncertain transfers never permit closure or source replacement until reconciliation.</summary>
    [DpcSqlFact]
    public async Task EncUncertainTransferBlocksRejectedPackageClosure() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        c.CurrentValue.Mode = SendToIcEncMode.Live;
        await c.Initialize(Source);
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        await ProduceEnc(c);
        await c.Apply(await c.Get(Source), PackageAction.Publish);
        var send = await c.Claim(PublishDataset);
        var inputs = (await c.Jobs.VerifyAsync(send.JobId, new(send.Lease, Prepare: true), Sid, default)).Publication!;
        await c.Receipts.CompleteAsync(send.JobId, new(send.Lease, Transfers: inputs.Select(x => new PublicationOutcome(x.DeliveryId, x.DatasetName == Peer)).ToArray()), Sid, default);
        var rejected = inputs.Single(x => x.DatasetName == Peer);
        var uncertain = inputs.Single(x => x.DatasetName == Source);
        await c.Apply(await c.Get(Source), PackageAction.Acknowledge, new(rejected.DeliveryId, rejected.Edition, rejected.Update, DeliveryDecision.Rejected, "rejected-peer", null));
        var locked = await c.Get(Source);
        Assert.Equal(LifecycleStatus.InTransit, locked.Status);
        Assert.Empty(locked.AvailableActions);
        await Assert.ThrowsAsync<WorkflowConflict>(() => c.Apply(locked, PackageAction.Acknowledge));
        Assert.DoesNotContain((await c.ScanEnc(addEdit: true)).Windows, x => x.DatasetName == Source);
        await c.Distribution.ReconcileAsync(send.JobId, uncertain.DeliveryId, new(false, true, "confirmed-absent"), Sid, default);
        await c.Apply(await c.Get(Source), PackageAction.Acknowledge);
        Assert.Equal(LifecycleStatus.Idle, (await c.Get(Source)).Status);
        await c.ScanEnc();
        await BuildSnapshot(c);
        Assert.Equal(LifecycleStatus.Exporting, (await c.Get(Source)).Status);
    }

    /// <summary>Unanimous live acceptance preserves the exact candidates through exhausted registration and manual recovery.</summary>
    [DpcSqlFact]
    public async Task AcceptedEncRegistrationRecoversWithoutAnotherDelivery() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        c.CurrentValue.Mode = SendToIcEncMode.Live;
        await c.Initialize(Source);
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        await ProduceEnc(c);
        var transfers = await SendEnc(c);
        foreach (var t in transfers)
            await c.Apply(await c.Get(Source), PackageAction.Acknowledge, new(t.DeliveryId, t.Edition, t.Update, DeliveryDecision.Accepted, "accepted-" + t.DatasetName, null));
        var registration = await c.Claim(CatalogueDataset);
        for (var attempt = 1; attempt <= 3; attempt++) {
            await db.ExecuteAsync("UPDATE dbo.JobReceipt SET expires_at_utc=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE lease_id=@LeaseId", registration.Lease);
            Assert.True(await c.Completion.RecoverExpiredAsync(default));
            if (attempt < 3) {
                await db.ExecuteAsync("UPDATE dbo.Job SET available_at_utc=SYSUTCDATETIME() WHERE job_id=@JobId", new { registration.JobId });
                registration = await c.Claim(CatalogueDataset);
                Assert.Equal(attempt + 1, registration.Attempt);
            }
        }
        var accepted = await c.Get(Source);
        Assert.Equal([PackageAction.CatalogueDataset], accepted.AvailableActions);
        await c.Apply(accepted, PackageAction.CatalogueDataset);
        registration = await c.Claim(CatalogueDataset);
        c.EncPublished = true;
        c.Marker = transfers.Single(t => t.DatasetName == Source).CandidateId;
        await c.Receipts.CompleteAsync(registration.JobId, new(registration.Lease), Sid, default);
        Assert.Equal(LifecycleStatus.Idle, (await c.Get(Source)).Status);
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.CandidateDelivery"));
        Assert.Equal(4, (await c.Get(Source)).Products.Single(x => x.DatasetName == Source).PublishedEdition);
    }

    /// <summary>A stale or incomplete mapping cannot consume its source window or prevent unrelated production.</summary>
    [DpcSqlFact]
    public async Task UnsynchronizedMembershipDoesNotBlockAnotherEnc() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db) { ExtraPair = true };
        await c.Initialize(Source);
        c.Moved = true; // Authoritative mapping changed before the SQL membership sync.
        var plan = await c.ScanEnc(addEdit: true, dataset: "101DKOTHER");
        Assert.DoesNotContain(plan.Windows, w => w.DatasetName == Source);
        Assert.Contains(plan.Windows, w => w.DatasetName == "101DKOTHER");
        Assert.Equal(LifecycleStatus.Exporting, (await c.Get("101DKOTHER")).Status);
        Assert.Equal(0, await c.Sync());
        var incomplete = await c.Get(Source);
        Assert.True(incomplete.CatalogueConflict);
        Assert.DoesNotContain("Export", incomplete.AvailableActions.Select(a => a.ToString()));
        Assert.DoesNotContain(PackageAction.Publish, incomplete.AvailableActions);
        c.Moved = false;
        Assert.Equal(0, await c.Sync());
        Assert.False((await c.Get(Source)).CatalogueConflict);
        Assert.Contains((await c.ScanEnc()).Windows, w => w.DatasetName == Source);
    }

    /// <summary>Idle authoritative edition changes are observed; active candidates cannot be silently rebased.</summary>
    [DpcSqlFact]
    public async Task CatalogueVersionsCannotRebaseActiveEnc() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var c = new Fixture(db);
        await c.Initialize(Source);
        c.EncPublished = true;
        Assert.Equal(0, await c.Sync());
        Assert.Equal(4, (await c.Get(Source)).Products.Single(x => x.DatasetName == Source).PublishedEdition);
        await c.ScanEnc(addEdit: true);
        await BuildSnapshot(c);
        c.EncPublished = false;
        Assert.True(await c.Sync() > 0);
        Assert.True((await c.Get(Source)).CatalogueConflict);
        Assert.Equal(4, (await c.Get(Source)).Products.Single(x => x.DatasetName == Source).PublishedEdition);
        Assert.DoesNotContain((await c.ScanEnc()).Windows, x => x.DatasetName == Source);
    }

    private static Task<DateTimeOffset> Cutoff(DpcSqlDatabase db) =>
        db.QueryAsync<DateTimeOffset>("SELECT source_through_utc FROM dbo.Package WHERE package_name=@name", new { name = Source });

    private static async Task BuildSnapshot(Fixture fixture) {
        var job = await fixture.Claim(ExportDataset);
        Assert.Null(job.EncMember);
        var plan = (await fixture.Jobs.VerifyAsync(job.JobId, new(job.Lease), Sid, default)).Snapshot!;
        await fixture.Receipts.CompleteAsync(job.JobId, new(job.Lease, Snapshot: new(job.Lease, $"CellName: {Source}.000", plan.RequiredFeatures) { PriorPublishedMembers = [] }), Sid, default);
    }

    private static async Task Validate(Fixture c, bool passed = true) {
        var validation = await c.Claim(ValidateDataset);
        await c.Upload(validation.JobId, validation.Lease, Sid, passed, new FormFileCollection {
            Part("ValidationDiagnostic", $"{Source}-validation-summary.json", System.Text.Encoding.UTF8.GetBytes(passed ? "{\"numCritical\":0}" : "{\"numCritical\":1}"))
        }, default);
    }

    private static async Task ProduceEnc(Fixture c, bool passed = true) {
        for (var i = 0; i < 2; i++) await Compile(c, await c.Claim(ExportDataset));
        await Validate(c, passed);
    }

    private static async Task<PublicationInput[]> SendEnc(Fixture c) {
        await c.Apply(await c.Get(Source), PackageAction.Publish);
        var send = await c.Claim(PublishDataset);
        var inputs = (await c.Jobs.VerifyAsync(send.JobId, new(send.Lease, Prepare: true), Sid, default)).Publication!;
        Assert.Equal(2, inputs.Length);
        await c.Receipts.CompleteAsync(send.JobId, new(send.Lease, Transfers: inputs.Select(t => new PublicationOutcome(t.DeliveryId, true)).ToArray()), Sid, default);
        return inputs;
    }

    private static FormFile Part(string kind, string fileName, byte[] content) => new(new MemoryStream(content, false), 0, content.Length, kind, fileName);

    private static async Task Compile(Fixture fixture, ClaimedJob job) {
        using var buffer = new MemoryStream();
        var outputs = new FormFileCollection();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true)) {
            void Write(string path) {
                using var entry = zip.CreateEntry(path).Open();
                entry.WriteByte(1);
            }
            if (job.EncMember!.Specification == "S101") {
                Write($"S100_ROOT/{Source}.000");
                Write("S100_ROOT/CATALOG.XML");
                Write("S100_ROOT/CATALOG.SIGN");
                outputs.Add(Part("CatalogueSignature", "CATALOG.SIGN", [1]));
                outputs.Add(Part("CompilerIndex", "index", [2]));
            }
            else Write($"ENC_ROOT/{Peer}.000");
        }
        outputs.Add(Part("ExchangeSet", "exchange.zip", buffer.ToArray()));
        await fixture.Upload(job.JobId, job.Lease, Sid, null, outputs, default);
    }

    private sealed class Fixture : IS128Catalogue, IHostEnvironment, IOptionsMonitor<SendToIcEncOptions>
    {
        private readonly MembershipService membership;
        internal readonly PackageService Packages;
        internal readonly JobService Jobs;
        internal readonly JobReceiptService Receipts;
        internal readonly JobCompletionService Completion;
        internal readonly DetectionService Detection;
        internal readonly DistributionService Distribution;
        internal readonly ArtifactService Artifacts;

        internal readonly List<(string Dataset, EncFeatureChange Feature)> EncArchive;
        public Fixture(DpcSqlDatabase db, List<(string Dataset, EncFeatureChange Feature)>? archive = null) {
            EncArchive = archive ?? [];
            var database = new WorkflowDatabase(db.ConnectionFactory);
            var options = Options.Create(new ScheduledJobOptions());
            membership = new(database);
            Jobs = new(database, this, options, this, this);
            Completion = new(database, options);
            var exports = new ExportService(Jobs);
            Detection = new(database, this, new ConfigurationBuilder().Build(), this, Jobs, exports);
            var registration = new RegistrationService(database, this, Jobs, this);
            Distribution = new(database, Jobs, registration, this);
            Packages = new(database, this, this, this, exports, Distribution, registration);
            Artifacts = new(database, this, Jobs);
            Receipts = new(database, this, Jobs, Completion, Detection, exports, Distribution, registration,
                new ArtifactValidator(new TestBathymetricValidationVerifier()));
        }
        internal async Task<JobReceipt> Upload(Guid id, JobLease lease, string actor, bool? passed, IFormFileCollection files, CancellationToken token) =>
            await Receipts.AcceptFilesAsync(id, lease, actor, passed, await JobUpload.ReadFiles(files, token), token);

        internal bool Moved;
        internal int Edition;
        internal bool EncPublished;
        internal bool ExtraPair;
        internal int MarkerReads;
        internal Guid Marker;
        public bool IsAvailable => true;
        public IReadOnlyList<CatalogueMember> Members => [
            new(Source,Source,"S-101",EncPublished ? 4 : 3,0), new("101DKNEW","101DKNEW","S-101",0,0),
            new(Moved ? "101DKNEW" : Source,Peer,"S-57",EncPublished ? 8 : 7,EncPublished ? 0 : 1),new(Dataset,Dataset,"S-102",Edition,0),
            ..(ExtraPair ? new CatalogueMember[] { new("101DKOTHER", "101DKOTHER", "S-101", 1, 0), new("101DKOTHER", "DKOTHER", "S-57", 1, 0) } : [])
        ];
        public Task<IReadOnlyList<CatalogueMember>> ObserveAsync(CancellationToken token) => Task.FromResult(Members);
        public Task<bool> HasBathymetricRegistrationAsync(BathymetricRegistrationIdentity identity, CancellationToken token) {
            MarkerReads++;
            return Task.FromResult(identity.CandidateId == Marker);
        }
        public Task<bool> HasEncRegistrationAsync(EncEvidence evidence, CancellationToken token) => throw new NotSupportedException();
        public IReadOnlyList<CatalogueMapMember> MapMembers(CancellationToken token) => throw new NotSupportedException();
        public Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token) => throw new NotSupportedException();
        public Task<string?> GetDatasetBoundary(string datasetName, string specification, CancellationToken token) => throw new NotSupportedException();
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public SendToIcEncOptions CurrentValue { get; } = new() { Mode = SendToIcEncMode.Simulation };
        SendToIcEncOptions IOptionsMonitor<SendToIcEncOptions>.Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<SendToIcEncOptions, string?> listener) => null;
        internal Task<int> Sync() => membership.SyncAsync(Members, default);
        internal async Task<Package> Initialize(string name) { await Sync(); return await Get(name); }
        internal async Task<Package> Get(string name) => Assert.Single(await Packages.ListAsync(name, default));
        internal Task<Guid?> Apply(Package p, PackageAction action, DeliveryNotice? notice = null) =>
            Packages.ExecuteAsync(p.PackageName, action, Sid, default, notice);
        internal async Task<ClaimedJob> Claim(ScheduledJobType type) {
            var request = new ClaimJobRequest(Guid.NewGuid(), Guid.NewGuid(), type);
            var claim = Assert.IsType<ClaimedJob>(await Jobs.ClaimAsync(request, Sid, default));
            Assert.Equal(claim.Lease, (await Jobs.ClaimAsync(request, Sid, default))!.Lease);
            return claim;
        }
        /// <summary>Fake the archive using exact API-issued boundaries; the fixture survives API restarts.</summary>
        internal async Task<EncScanPlan> ScanEnc(bool addEdit = false, string dataset = Source) {
            await Detection.EnqueueAsync(new(Guid.NewGuid(), DetectENCChanges), default);
            var claim = await Claim(DetectENCChanges);
            var plan = (await Jobs.VerifyAsync(claim.JobId, new(claim.Lease), Sid, default)).Scan!;
            if (addEdit) EncArchive.Add((dataset, new(Guid.NewGuid().ToString("D"), "DepthArea", plan.ThroughUtc, false, true, ["depthRangeMinimumValue"])));
            var changes = plan.Windows.Where(w => w.DatasetName == dataset)
                .Select(w => new EncSourceChange(w.DatasetName, w.AfterUtc, EncArchive.Where(f => f.Dataset == w.DatasetName).Select(f => f.Feature).Where(f => f.EditedAtUtc > w.AfterUtc && f.EditedAtUtc <= plan.ThroughUtc).ToArray()))
                .Where(x => x.Changes.Length > 0).ToArray();
            var receipt = await Receipts.CompleteAsync(claim.JobId, new(claim.Lease, Changes: changes), Sid, default);
            Assert.Equal(receipt, await Receipts.CompleteAsync(claim.JobId, new(claim.Lease, Changes: changes), Sid, default));
            return plan;
        }
        internal Task<ClaimedJob> Baseline() => Scan(true);
        internal async Task<ClaimedJob> Scan(bool baseline = false) {
            await Detection.EnqueueAsync(new(Guid.NewGuid(), DetectBathymetricSurfaceChanges), default);
            var claim = await Claim(DetectBathymetricSurfaceChanges);
            await Receipts.CompleteAsync(claim.JobId, new(claim.Lease, BathymetricChanges: baseline ? [] : [Dataset]), Sid, default);
            return claim;
        }
        internal async Task Produce() {
            await Scan();
            var job = await Claim(ExportBathymetricSurface);
            var plan = (await Jobs.VerifyAsync(job.JobId, new(job.Lease, Prepare: true), Sid, default)).BathymetricExport!;
            using var zip = ExchangeSet(plan.Edition);
            var receipt = await Upload(job.JobId, job.Lease, Sid, true, Files(zip), default);
            Assert.Equal(receipt, await Upload(job.JobId, job.Lease, Sid, true, Files(zip), default));
            Assert.Equal(plan.CandidateId, (await Get(Dataset)).Products[0].CurrentCandidate!.CandidateId);
        }
        internal async Task<PublicationInput> Send() {
            await Apply(await Get(Dataset), PackageAction.Publish);
            var job = await Claim(PublishBathymetricSurface);
            var plan = await Jobs.VerifyAsync(job.JobId, new(job.Lease, Prepare: true), Sid, default);
            var delivery = Assert.Single(plan.Publication!);
            await Receipts.CompleteAsync(job.JobId, new(job.Lease, Transfers: [new(delivery.DeliveryId, true)]), Sid, default);
            return delivery;
        }
    }
    /// <summary>Constructs the minimal signed-layout fixture for one declared S-102 edition.</summary>
    internal static MemoryStream ExchangeSet(int edition) {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)) {
            Add("S100_ROOT/CATALOG.XML", $"<catalogue><S100_DatasetDiscoveryMetadata><fileName>{Dataset}.H5</fileName><editionNumber>{edition}</editionNumber></S100_DatasetDiscoveryMetadata></catalogue>");
            Add("S100_ROOT/CATALOG.SIGN", "test signature");
            Add($"S100_ROOT/S-102/DATASET_FILES/{Dataset}.H5", "test dataset");

            void Add(string name, string content) {
                using var output = new StreamWriter(zip.CreateEntry(name).Open());
                output.Write(content);
            }
        }
        stream.Position = 0;
        return stream;
    }

    /// <summary>Creates a producer multipart file backed by the local fixture.</summary>
    private static FormFileCollection Files(MemoryStream zip) {
        var report = new MemoryStream(TestBathymetricValidationVerifier.Report(zip.ToArray()));
        return [new FormFile(zip, 0, zip.Length, "exchangeSet", "exchange.zip"),
            new FormFile(report, 0, report.Length, "validationReport", "validation.vld")];
    }

}