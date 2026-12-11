using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution.Bathymetry;
using ProductCatalogue.Scheduler.Jobs;

namespace TestProductCatalogueAPI;

/// <summary>Verifies that Scheduler executes the API-owned scan window and confirms only a completed scan.</summary>
public sealed class DetectBathymetricSurfaceChangesJobTests
{
    private static readonly DateTimeOffset Through = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    /// <summary>A completed scan uses the issued UTC bounds and returns the detector’s actual affected datasets.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedScanReturnsAffectedDatasets(bool hasPreviousCheckpoint) {
        var plan = new BathymetricScanPlan(hasPreviousCheckpoint ? Through.AddHours(-1) : null, Through);
        using var cancellation = new CancellationTokenSource();
        var job = new DetectBathymetricSurfaceChangesJob(new TestDetector((lastRunUtc, throughUtc, token) => {
            Assert.Equal(plan.AfterUtc?.UtcDateTime, lastRunUtc);
            Assert.Equal(hasPreviousCheckpoint ? DateTimeKind.Utc : (DateTimeKind?)null, lastRunUtc?.Kind);
            Assert.Equal(Through.UtcDateTime, throughUtc);
            Assert.Equal(DateTimeKind.Utc, throughUtc.Kind);
            Assert.Equal(cancellation.Token, token);
            return Task.FromResult<IReadOnlyList<string>>(["AFFECTED001"]);
        }));

        Assert.Equal(new[] { "AFFECTED001" }, await job.RunAsync(plan, cancellation.Token));
    }

    /// <summary>A detector exception prevents a completion result.</summary>
    [Fact]
    public async Task UnimplementedDetectorProducesNoCompletion() {
        var job = new DetectBathymetricSurfaceChangesJob(new TestDetector((_, _, _) => throw new NotImplementedException()));

        await Assert.ThrowsAsync<NotImplementedException>(() =>
            job.RunAsync(new BathymetricScanPlan(null, Through), CancellationToken.None));
    }

    /// <summary>Cancellation after detection prevents a completion result.</summary>
    [Fact]
    public async Task CancelledScanProducesNoCompletion() {
        using var cancellation = new CancellationTokenSource();
        var job = new DetectBathymetricSurfaceChangesJob(new TestDetector((_, _, _) => {
            cancellation.Cancel();
            return Task.FromResult<IReadOnlyList<string>>([]);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            job.RunAsync(new BathymetricScanPlan(null, Through), cancellation.Token));
    }

    /// <summary>An invalid callback window must never reach the detector.</summary>
    [Fact]
    public async Task NonIncreasingScanWindowIsRejected() {
        var job = new DetectBathymetricSurfaceChangesJob(new TestDetector((_, _, _) => throw new NotSupportedException()));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            job.RunAsync(new BathymetricScanPlan(Through, Through), CancellationToken.None));
    }

    private sealed class TestDetector(Func<DateTime?, DateTime, CancellationToken, Task<IReadOnlyList<string>>> detect) : IBathymetricSurfaceChangeDetector
    {
        public Task<IReadOnlyList<string>> DetectAsync(DateTime? lastSuccessfulRunUtc, DateTime scanThroughUtc, CancellationToken cancellationToken) =>
            detect(lastSuccessfulRunUtc, scanThroughUtc, cancellationToken);
    }
}
