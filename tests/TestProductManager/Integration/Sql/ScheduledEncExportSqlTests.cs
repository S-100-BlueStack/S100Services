using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Scheduling;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises the real SQL transaction from a verified ENC snapshot through validation.</summary>
public sealed class ScheduledEncExportSqlTests
{
    private const string Source = "101DK005ESBJG";
    private const string Mapped = "DK5ESBJG";
    private const string Sid = "S-1-5-21-1-2-3-1001";

    /// <summary>A wrong member fence rolls back the pair; compiler result, artifacts and validation job commit together.</summary>
    [DpcSqlFact]
    public async Task ReservesBothVersionsAndDurablyQueuesValidation() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var packages = db.CreateEncPackageRepository();
        var queue = db.CreateScheduledJobs();
        await SeedTracksAsync(db);
        var package = Package();
        var bad = new EncQueueReservation(new(3, 5, 4), new(6, 1, 7), 2);
        Assert.False(await packages.TryCreateScheduledAsync(package, bad, default));
        Assert.Null(await packages.GetByIdAsync(package.Id, default));
        Assert.Empty(await queue.ListAsync(false, default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductRevision;"));

        Assert.True(await packages.TryCreateScheduledAsync(package, Expected(), default));
        Assert.False(await packages.TryCreateScheduledAsync(package, Expected(), default));
        var claims = new[] {
            Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default)),
            Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default))
        };
        var s101 = Assert.Single(claims, claim => claim.EncMember!.Specification == "S101");
        var s57 = Assert.Single(claims, claim => claim.EncMember!.Specification == "S57");
        Assert.Equal(package.Id, s101.EncMember!.PackageId);
        Assert.Equal(package.Id, s57.EncMember!.PackageId);
        Assert.Equal((3, 5, 4), (s101.EncMember.PublishedEdition, s101.EncMember.PublishedUpdate, s101.EncMember.Edition));
        Assert.Equal((6, 2, 7), (s57.EncMember.PublishedEdition, s57.EncMember.PublishedUpdate, s57.EncMember.Edition));
        Assert.NotEqual(s101.EncMember.RevisionId, s57.EncMember.RevisionId);

        using var sharedSnapshot = new MemoryStream();
        Assert.True(await queue.StreamEncInputAsync(s57.JobId, s57.Lease, Sid, sharedSnapshot, default));
        Assert.Equal(package.DatasetYaml, System.Text.Encoding.Unicode.GetString(sharedSnapshot.ToArray()));

        var parts = new[] { Part("ExchangeSet"), Part("CompilerIndex"), Part("CatalogueSignature") };
        var resultHash = SHA256.HashData("compiler result"u8);
        Assert.Null(await queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, false, null, parts, resultHash, default));
        Assert.Null(await queue.SubmitEncAsync(s101.JobId, s57.Lease, Sid, true, null, parts, resultHash, default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductArtifact;"));

        // Force the durable follow-on insert to fail after the result files have been written.
        await db.ExecuteAsync("ALTER TABLE dbo.Job ADD CONSTRAINT CK_Test_NoValidation CHECK (job_type <> 3);");
        await Assert.ThrowsAsync<SqlException>(() => queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, true, null, parts, resultHash, default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductArtifact;"));
        Assert.Equal(ProductState.Exporting, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        Assert.Null(await db.QueryAsync<byte[]?>("SELECT result_sha256 FROM dbo.JobReceipt WHERE lease_id = @LeaseId;", s101.Lease));
        await db.ExecuteAsync("ALTER TABLE dbo.Job DROP CONSTRAINT CK_Test_NoValidation;");

        var result = await queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, true, null, parts, resultHash, default);
        Assert.Equal(ScheduledJobState.Succeeded, result?.State);
        Assert.Equal(resultHash, await db.QueryAsync<byte[]>("SELECT result_sha256 FROM dbo.JobReceipt WHERE lease_id = @LeaseId;", s101.Lease));
        Assert.Equal(result, await queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, false, null, parts, resultHash, default));
        Assert.Null(await queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, true, null, parts, new byte[32], default));

        var validation = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ValidateDataset), Sid, default));
        Assert.Equal(s101.EncMember.RevisionId, validation.EncMember!.RevisionId);
        Assert.NotEqual(s101.EncMember.WorkflowVersion, validation.EncMember.WorkflowVersion);
        Assert.Equal(await db.QueryAsync<Guid>("SELECT product_artifact_id FROM dbo.ProductArtifact WHERE artifact_kind = 'ExchangeSet';"), validation.EncMember.ExchangeSetId);
        using var validationInput = new MemoryStream();
        Assert.True(await queue.StreamEncInputAsync(validation.JobId, validation.Lease, Sid, validationInput, default));
        Assert.Equal("ExchangeSet"u8.ToArray(), validationInput.ToArray());
        var decision = await queue.SubmitEncAsync(validation.JobId, validation.Lease, Sid, true, false,
            [Part("ValidationDiagnostic")], SHA256.HashData("critical result"u8), default);
        Assert.Equal(ScheduledJobState.Succeeded, decision?.State);
        Assert.Equal(ProductState.Error, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        Assert.Equal(ScheduledJobState.Succeeded,
            (await queue.SubmitEncAsync(s57.JobId, s57.Lease, Sid, true, null, [Part("ExchangeSet")], resultHash, default))?.State);
        Assert.Equal(ProductState.ReadyForDistribution, (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!.State);
        var wrongArtifact = await db.QueryAsync<Guid>("""
            SELECT product_artifact_id FROM dbo.ProductArtifact WHERE product_revision_id = @RevisionId AND artifact_kind = 'ExchangeSet';
            """, s57.EncMember);
        var mismatch = await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync("""
            UPDATE dbo.Job SET input_artifact_id = @WrongArtifact WHERE job_id = @JobId;
            """, new { WrongArtifact = wrongArtifact, validation.JobId }));
        Assert.Equal(547, mismatch.Number);
        Assert.Null(await queue.ClaimAsync(Request(ScheduledJobType.ValidateDataset), Sid, default));
        Assert.Single((await queue.ListAsync(false, default, package.Id)).Where(job => job.JobType == ScheduledJobType.ValidateDataset));
    }

    /// <summary>A pending S-57 validation from an old API must never reach the worker or record a validator verdict.</summary>
    [DpcSqlFact]
    public async Task ObsoleteS57ValidationIsSupersededBeforeClaim() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await SeedTracksAsync(db);
        var queue = db.CreateScheduledJobs();
        Assert.True(await db.CreateEncPackageRepository().TryCreateScheduledAsync(Package(), Expected(), default));
        var first = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default));
        var mapped = first.EncMember!.Specification == "S57" ? first :
            Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default));
        Assert.Equal(ScheduledJobState.Succeeded, (await queue.SubmitEncAsync(mapped.JobId, mapped.Lease, Sid, true, null,
            [Part("ExchangeSet")], new byte[32], default))?.State);
        var obsolete = Guid.NewGuid();
        await db.ExecuteAsync("""
            UPDATE t SET state = @Validating FROM dbo.ProductExportTrack t
            JOIN dbo.ProductRevision r ON r.product_export_track_id = t.product_export_track_id WHERE r.product_revision_id = @RevisionId;
            INSERT dbo.Job(job_id, operation_id, job_type, state, created_at_utc, available_at_utc, scan_through_utc, attempt, max_attempts,
                package_id, revision_id, expected_track_version, input_artifact_id, payload)
            SELECT @Id, NEWID(), 3, 0, SYSUTCDATETIME(), SYSUTCDATETIME(), e.scan_through_utc, 0, 3,
                e.package_id, e.revision_id, t.row_version, a.product_artifact_id, e.payload
            FROM dbo.Job e JOIN dbo.ProductRevision r ON r.product_revision_id = e.revision_id
            JOIN dbo.ProductExportTrack t ON t.product_export_track_id = r.product_export_track_id
            JOIN dbo.ProductArtifact a ON a.product_revision_id = e.revision_id AND a.artifact_kind = 'ExchangeSet'
            WHERE e.job_id = @JobId;
            """, new { Id = obsolete, mapped.JobId, RevisionId = mapped.EncMember!.RevisionId, Validating = ProductState.Validating });
        Assert.Null(await queue.ClaimAsync(Request(ScheduledJobType.ValidateDataset), Sid, default));
        var status = Assert.IsType<ScheduledJobStatus>(await queue.GetAsync(obsolete, default));
        Assert.Equal(ScheduledJobState.Superseded, status.State);
        Assert.Equal(0, status.Attempt);
        Assert.Equal(ProductState.ReadyForDistribution, (await db.Workflows.GetTrackAsync(Mapped, ProductSpecification.S57))!.State);
    }

    /// <summary>Lease expiry, cancellation and a different workflow token each reject output for that attempt.</summary>
    [DpcSqlFact]
    public async Task StaleExecutionsCannotWriteArtifacts() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await SeedTracksAsync(db);
        var queue = db.CreateScheduledJobs();
        Assert.True(await db.CreateEncPackageRepository().TryCreateScheduledAsync(Package(), Expected(), default));

        var a = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default));
        var b = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default));
        Assert.True(await queue.CancelAsync(a.JobId, default));
        await db.ExecuteAsync("""
            UPDATE t SET updated_at_utc = SYSUTCDATETIME() FROM dbo.ProductExportTrack t
            JOIN dbo.ProductRevision r ON r.product_export_track_id = t.product_export_track_id
            JOIN dbo.Job j ON j.revision_id = r.product_revision_id WHERE j.job_id = @JobId;
            """, b);
        Assert.Null(await queue.CheckLeaseAsync(b.JobId, b.Lease, Sid, true, default));
        foreach (var claim in new[] { a, b }) {
            var artifacts = claim.EncMember!.Specification == "S101"
                ? new[] { Part("ExchangeSet"), Part("CompilerIndex"), Part("CatalogueSignature") } : [Part("ExchangeSet")];
            Assert.Null(await queue.SubmitEncAsync(claim.JobId, claim.Lease, Sid, true, null, artifacts, new byte[32], default));
        }
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductArtifact;"));
    }

    /// <summary>Neither queued nor executing ENC work can be independently held by its member track.</summary>
    [DpcSqlTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncMemberHoldCannotInterruptQueuedOrRunningWork(bool validation) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var (queue, track, target, type) = await SeedHoldScenarioAsync(db, validation);
        Assert.False(await db.Workflows.SetManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        Assert.False(await db.Workflows.ClearManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        var claim = await queue.ClaimAsync(Request(type), Sid, default);
        if (claim?.JobId != target)
            claim = await queue.ClaimAsync(Request(type), Sid, default);
        Assert.NotNull(claim);
        Assert.Equal(target, claim.JobId);
        Assert.False(await db.Workflows.SetManualFreezeAsync(track.Id, "test", DateTime.UtcNow));
        Assert.NotNull(await queue.CheckLeaseAsync(target, claim.Lease, Sid, renew: true, default));
    }

    /// <summary>A changed workflow token supersedes a queued attempt and settles the exact stranded candidate.</summary>
    [DpcSqlTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededQueuedWorkCannotLeaveTheExactCandidateInProgress(bool validation) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var (queue, track, target, type) = await SeedHoldScenarioAsync(db, validation);
        await db.ExecuteAsync("UPDATE dbo.ProductExportTrack SET updated_at_utc = SYSUTCDATETIME() WHERE product_export_track_id = @Id;", new { track.Id });
        for (var attempt = 0; attempt < 2; attempt++)
            await queue.ClaimAsync(Request(type), Sid, default);
        Assert.Equal(ScheduledJobState.Superseded, (await queue.GetAsync(target, default))?.State);
        Assert.Equal(ProductState.Error, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
    }

    private static async Task<(ScheduledJobRepository Queue, ProductExportTrackRecord Track, Guid Target, ScheduledJobType Type)> SeedHoldScenarioAsync(DpcSqlDatabase db, bool validation) {
        await SeedTracksAsync(db);
        var queue = db.CreateScheduledJobs();
        Assert.True(await db.CreateEncPackageRepository().TryCreateScheduledAsync(Package(), Expected(), default));
        var track = (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!;
        var target = await db.QueryAsync<Guid>("""
            SELECT j.job_id FROM dbo.Job j JOIN dbo.ProductRevision r ON r.product_revision_id = j.revision_id
            WHERE r.product_export_track_id = @Id AND j.job_type = 2;
            """, new { track.Id });
        if (!validation)
            return (queue, track, target, ScheduledJobType.ExportDataset);
        var export = await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default);
        if (export?.JobId != target)
            export = await queue.ClaimAsync(Request(ScheduledJobType.ExportDataset), Sid, default);
        Assert.NotNull(export);
        var compiled = await queue.SubmitEncAsync(target, export.Lease, Sid, true, null,
            [Part("ExchangeSet"), Part("CompilerIndex"), Part("CatalogueSignature")], SHA256.HashData("compiler result"u8), default);
        Assert.Equal(ScheduledJobState.Succeeded, compiled?.State);
        target = await db.QueryAsync<Guid>("""
            SELECT validation.job_id FROM dbo.Job validation JOIN dbo.Job export ON export.revision_id = validation.revision_id
            WHERE export.job_id = @Id AND validation.job_type = 3;
            """, new { Id = target });
        return (queue, track, target, ScheduledJobType.ValidateDataset);
    }

    private static async Task SeedTracksAsync(DpcSqlDatabase db) {
        await db.Workflows.GetOrCreateTrackAsync(Source, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 3, 5);
        await db.Workflows.GetOrCreateTrackAsync(Mapped, ProductSpecification.S57, ExportEngineKind.IsoIec8211, 6, 2);
    }

    private static EncPackage Package() {
        var now = DateTime.UtcNow;
        return new() { Id = Guid.NewGuid(), SourceDatasetName = Source, S57DatasetName = Mapped,
            ScanFromUtc = now.AddHours(-1), DetectedAtUtc = now, BuiltAtUtc = now, DatasetYaml = "verified snapshot", SummaryYaml = "summary" };
    }

    private static EncQueueReservation Expected() => new(new(3, 5, 4), new(6, 2, 7), 2);
    private static ClaimJobRequest Request(ScheduledJobType type) => new(Guid.NewGuid(), Guid.NewGuid(), type);

    private static ScheduledJobRepository.EncOutput Part(string kind) {
        var bytes = System.Text.Encoding.UTF8.GetBytes(kind);
        return new(kind, $"{kind}.bin", new FormFile(new MemoryStream(bytes, false), 0, bytes.Length, kind, $"{kind}.bin"),
            SHA256.HashData(bytes));
    }
}
