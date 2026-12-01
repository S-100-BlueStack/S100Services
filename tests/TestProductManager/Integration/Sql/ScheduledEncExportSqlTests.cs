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
            Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportEncMember), Sid, default)),
            Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportEncMember), Sid, default))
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
        await db.ExecuteAsync("ALTER TABLE dbo.ScheduledJob ADD CONSTRAINT CK_Test_NoValidation CHECK (job_type <> 3);");
        await Assert.ThrowsAsync<SqlException>(() => queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, true, null, parts, resultHash, default));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductArtifact;"));
        Assert.Equal(ProductState.Exporting, (await db.Workflows.GetTrackAsync(Source, ProductSpecification.S101))!.State);
        await db.ExecuteAsync("ALTER TABLE dbo.ScheduledJob DROP CONSTRAINT CK_Test_NoValidation;");

        var result = await queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, true, null, parts, resultHash, default);
        Assert.Equal(ScheduledJobState.Succeeded, result?.State);
        Assert.Equal(result, await queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, false, null, parts, resultHash, default));
        Assert.Null(await queue.SubmitEncAsync(s101.JobId, s101.Lease, Sid, true, null, parts, new byte[32], default));

        var validation = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ValidateEncMember), Sid, default));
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
        Assert.Null(await queue.QueueValidationAsync(s101.JobId, Source, s57.EncMember.RevisionId, default));
        var revalidation = Assert.IsType<Guid>(await queue.QueueValidationAsync(s101.JobId, Source, s101.EncMember.RevisionId, default));
        var secondLease = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ValidateEncMember), Sid, default));
        Assert.Equal(revalidation, secondLease.JobId);
        Assert.Equal(validation.EncMember.ExchangeSetId, secondLease.EncMember!.ExchangeSetId);
        Assert.Equal(2, (await queue.ListAsync(false, default, package.Id)).Count(job => job.JobType == ScheduledJobType.ValidateEncMember));
    }

    /// <summary>Lease expiry, cancellation and a different workflow token each reject output for that attempt.</summary>
    [DpcSqlFact]
    public async Task StaleExecutionsCannotWriteArtifacts() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        await SeedTracksAsync(db);
        var queue = db.CreateScheduledJobs();
        Assert.True(await db.CreateEncPackageRepository().TryCreateScheduledAsync(Package(), Expected(), default));

        var a = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportEncMember), Sid, default));
        var b = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(ScheduledJobType.ExportEncMember), Sid, default));
        Assert.True(await queue.CancelAsync(a.JobId, default));
        await db.ExecuteAsync("""
            UPDATE t SET updated_at_utc = SYSUTCDATETIME() FROM dbo.ProductExportTrack t
            JOIN dbo.ScheduledEncMember m ON m.track_id = t.product_export_track_id WHERE m.export_job_id = @JobId;
            """, b);
        Assert.Null(await queue.CheckLeaseAsync(b.JobId, b.Lease, Sid, true, default));
        foreach (var claim in new[] { a, b }) {
            var artifacts = claim.EncMember!.Specification == "S101"
                ? new[] { Part("ExchangeSet"), Part("CompilerIndex"), Part("CatalogueSignature") } : [Part("ExchangeSet")];
            Assert.Null(await queue.SubmitEncAsync(claim.JobId, claim.Lease, Sid, true, null, artifacts, new byte[32], default));
        }
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductArtifact;"));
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
