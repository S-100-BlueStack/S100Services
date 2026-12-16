using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Scheduling;

namespace TestProductCatalogueAPI;

/// <summary>Exercise the request, lease and artifact boundaries without a database or native providers.</summary>
public sealed class JobBoundaryTests
{
    /// <summary>Only the authenticated worker holding the current unexpired attempt may submit results.</summary>
    [Fact]
    public void LeaseChecksIncludeAllIdentitiesAndExactExpiry() {
        var now = DateTimeOffset.UnixEpoch;
        var job = new Job {
            State = ScheduledJobState.Running, WorkerSid = "worker",
            InstanceId = Guid.NewGuid(), LeaseId = Guid.NewGuid(), OperationId = Guid.NewGuid(),
            ExpiresAtUtc = now.AddMinutes(2)
        };
        var lease = job.Lease;
        job.Check(lease, "worker", now);
        Assert.Throws<WorkflowConflict>(() => job.Check(lease with { InstanceId = Guid.Empty }, "worker", now));
        Assert.Throws<WorkflowConflict>(() => job.Check(lease with { OperationId = Guid.Empty }, "worker", now));
        Assert.Throws<WorkflowConflict>(() => job.Check(lease with { LeaseId = Guid.Empty }, "worker", now));
        Assert.Throws<WorkflowConflict>(() => job.Check(lease, "other", now));
        Assert.Throws<WorkflowConflict>(() => job.Check(lease, "worker", job.ExpiresAtUtc));
        job.CancellationRequested = true;
        Assert.Throws<WorkflowConflict>(() => job.Check(lease, "worker", now));
        job.Check(lease, "worker", now, allowCancellation: true);
        job.State = ScheduledJobState.Cancelled;
        Assert.Throws<WorkflowConflict>(() => job.Check(lease, "worker", now, allowCancellation: true));
    }

    /// <summary>Workers and operators must both reject an artifact whose stored bytes changed.</summary>
    [Fact]
    public void ChangedBytesInvalidateTheStoredDigest() {
        byte[] content = [1, 2, 3];
        var artifact = new StoredArtifact("exchange.zip", content, Convert.ToHexString(SHA256.HashData(content)));
        Assert.Same(content, artifact.VerifiedContent());
        content[0] = 4;
        Assert.Throws<WorkflowConflict>(() => artifact.VerifiedContent());
    }

    /// <summary>Reading multipart content in a different order must preserve the replay identity.</summary>
    [Fact]
    public async Task MultipartOrderIsStableAndContentIsBoundToEachName() {
        var files = new FormFileCollection { Part("validationReport", "report.vld", 1), Part("exchangeSet", "exchange.zip", 2) };
        var results = await JobUpload.ReadFiles(files, default);
        Assert.Equal(new[] { "exchangeSet", "validationReport" }, results.Select(x => x.Kind));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(new byte[] { 2 })), results[0].Sha256);
        Assert.Equal("report.vld", results[1].FileName);
    }

    /// <summary>Reject ambiguous names before contacting a validator or persisting any file.</summary>
    [Theory]
    [InlineData("../bad.zip")]
    [InlineData("EXCHANGE.ZIP")]
    [InlineData(".")]
    public async Task InvalidOrDuplicateNamesFailAtTheRequestBoundary(string name) {
        var files = new FormFileCollection { Part("exchangeSet", "exchange.zip", 1), Part("validationReport", name, 2) };
        await Assert.ThrowsAsync<InvalidDataException>(() => JobUpload.ReadFiles(files, default));
    }

    /// <summary>External failure codes cannot control the outcome of unrelated work.</summary>
    [Fact]
    public void FailureCodesAreRestrictedToTheirExecutionCapability() {
        Assert.True(RetryPolicy.AcceptsFailure(ScheduledJobType.ExportBathymetricSurface, JobFailureCode.BathymetricCancelled));
        Assert.False(RetryPolicy.AcceptsFailure(ScheduledJobType.ExportDataset, JobFailureCode.BathymetricCancelled));
        Assert.False(RetryPolicy.AcceptsFailure(ScheduledJobType.ValidateDataset, JobFailureCode.TransferUncertain));
        Assert.True(RetryPolicy.AcceptsFailure(ScheduledJobType.PublishDataset, JobFailureCode.TransferUncertain));
        Assert.False(RetryPolicy.AcceptsFailure(ScheduledJobType.CatalogueDataset, JobFailureCode.LeaseExpired));
    }

    private static FormFile Part(string kind, string name, byte content) => new(new MemoryStream([content]), 0, 1, kind, name);
}
