using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;
using S100FC.ProductCatalogue.CatalogueMapping;
using S100FC.S128.ComplexAttributes;
using S100FC.S128.FeatureTypes;

namespace TestProductCatalogueAPI.Unit.Catalogue;

/// <summary>Exercises the managed catalogue cache without ArcGIS, SQL or a live geodatabase.</summary>
public sealed class S128CatalogueCacheTests
{
    private const string Source = "101DK005ESBJG";
    private const string Target = "DK5ESBJG";
    private const string Mapping = """
        {
          "featureBinding[0].association.code": "ProductMapping",
          "featureBinding[0].association.attributes.categoryOfProductMapping": 1,
          "featureBinding[0].featureType": "ElectronicProduct",
          "featureBinding[0].featureId": "F101"
        }
        """;

    /// <summary>A single startup observation serves independent versions, associations and geometry without additional native reads.</summary>
    [Fact]
    public async Task CachedLookupsDoNotInvokeTheReaderAgain() {
        using var cache = new S128CatalogueCache(new TestClock(), TimeSpan.FromMinutes(2));
        var reads = 0;
        await cache.RefreshAsync(_ => {
            reads++;
            return Task.FromResult(Snapshot(3, Target, 6));
        }, default);
        for (var i = 0; i < 100; i++) {
            var snapshot = cache.Read();
            Assert.Equal(2, snapshot.ProductCount);
            Assert.Equal(1, snapshot.EncPairCount);
            Assert.Equal(3, snapshot.Product(Source.ToLowerInvariant(), "s-101")!.editionNumber);
            Assert.Equal(Target, Assert.Single(snapshot.Mapped(Source, "S57")).datasetName);
            Assert.Equal(Source, Assert.Single(snapshot.Mapped(Target, "S101")).datasetName);
            Assert.Equal((new ElectronicProductVersion(Source, 3, 5), new ElectronicProductVersion(Target, 6, 2)), snapshot.EncVersions(Source));
            Assert.Equal("rectangle", snapshot.Aois("s-101")[Source]);
            Assert.Equal("footprint", snapshot.Boundary(Source, "S-101"));
        }
        Assert.Equal(1, reads);
        var returnedAois = cache.Read().Aois("S101");
        returnedAois.Clear();
        Assert.Single(cache.Read().Aois("S101"));
    }

    /// <summary>Readers observe either the previous complete generation or the new one, never a partial mapping or edition.</summary>
    [Fact]
    public async Task RefreshAtomicallyReplacesMappingAndVersions() {
        using var cache = new S128CatalogueCache(new TestClock(), TimeSpan.FromMinutes(2));
        var first = Snapshot(3, Target, 6);
        await cache.RefreshAsync(_ => Task.FromResult(first), default);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<S128CatalogueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = cache.RefreshAsync(_ => {
            started.SetResult();
            return finish.Task;
        }, default);
        await started.Task;
        Assert.Same(first, cache.Read());
        Assert.Equal(Target, cache.Read().EncVersions(Source).S57!.DatasetName);
        var second = Snapshot(4, "DKOTHER", 7);
        finish.SetResult(second);
        Assert.Same(second, await refresh);
        Assert.Same(second, cache.Read());
        Assert.Equal("DKOTHER", cache.Read().EncVersions(Source).S57!.DatasetName);
        Assert.Equal(4, cache.Read().EncVersions(Source).S101!.Edition);
        Assert.Null(cache.Read().Product(Target, "S57"));
        Assert.Equal(Target, first.EncVersions(Source).S57!.DatasetName);
    }

    /// <summary>Missing or expired snapshots are not confused with missing catalogue products; recovery needs a successful refresh.</summary>
    [Fact]
    public async Task FailedRefreshRetainsLastCompleteSnapshotUntilItExpires() {
        var clock = new TestClock();
        using var cache = new S128CatalogueCache(clock, TimeSpan.FromMinutes(2));
        Assert.False(cache.IsAvailable);
        Assert.Throws<CatalogueUnavailableException>(() => cache.Read());
        var original = Snapshot(3, Target, 6);
        await cache.RefreshAsync(_ => Task.FromResult(original), default);
        clock.Advance(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<IOException>(() => cache.RefreshAsync(_ => Task.FromException<S128CatalogueSnapshot>(new IOException()), default));
        Assert.True(cache.IsAvailable);
        Assert.Same(original, cache.Read());
        clock.Advance(TimeSpan.FromSeconds(90));
        Assert.False(cache.IsAvailable);
        Assert.Throws<CatalogueUnavailableException>(() => cache.Read());
        await cache.RefreshAsync(_ => Task.FromResult(Snapshot(4, Target, 7)), default);
        Assert.True(cache.IsAvailable);
        Assert.Equal(4, cache.Read().EncVersions(Source).S101!.Edition);
    }

    /// <summary>The hourly refresh interval leaves a bounded grace period for transient scan failures.</summary>
    [Fact]
    public async Task HourlyRefreshAllowsFiveMinuteRecoveryWindow() {
        var clock = new TestClock();
        Assert.Equal(TimeSpan.FromHours(1), S128CatalogueRefreshService.RefreshInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), S128CatalogueRefreshService.RetryInterval);
        Assert.Equal(TimeSpan.FromMinutes(65), S128SurfaceCatalogue.MaximumSnapshotAge);
        using var cache = new S128CatalogueCache(clock, S128SurfaceCatalogue.MaximumSnapshotAge);
        var snapshot = Snapshot(3, Target, 6);
        await cache.RefreshAsync(_ => Task.FromResult(snapshot), default);
        clock.Advance(S128CatalogueRefreshService.RefreshInterval);
        await Assert.ThrowsAsync<IOException>(() => cache.RefreshAsync(_ => Task.FromException<S128CatalogueSnapshot>(new IOException()), default));
        Assert.Same(snapshot, cache.Read());
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(cache.IsAvailable);
    }

    /// <summary>A cancellation or excessively slow read cannot publish a misleadingly fresh observation.</summary>
    [Fact]
    public async Task CancelledAndExpiredReadsDoNotPublish() {
        var clock = new TestClock();
        using var cache = new S128CatalogueCache(clock, TimeSpan.FromMinutes(2));
        var original = Snapshot(3, Target, 6);
        await cache.RefreshAsync(_ => Task.FromResult(original), default);
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.RefreshAsync(_ => {
            cancellation.Cancel();
            return Task.FromResult(Snapshot(4, Target, 7));
        }, cancellation.Token));
        Assert.Same(original, cache.Read());
        await Assert.ThrowsAsync<CatalogueUnavailableException>(() => cache.RefreshAsync(_ => {
            clock.Advance(TimeSpan.FromMinutes(2));
            return Task.FromResult(Snapshot(5, Target, 8));
        }, default));
        Assert.False(cache.IsAvailable);
    }

    /// <summary>Explicit refreshes serialize and each observes the state after it enters the refresh gate.</summary>
    [Fact]
    public async Task ConcurrentRefreshesDoNotOverlapOrPublishOutOfOrder() {
        using var cache = new S128CatalogueCache(new TestClock(), TimeSpan.FromMinutes(2));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<S128CatalogueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.RefreshAsync(_ => {
            started.SetResult();
            return finish.Task;
        }, default);
        await started.Task;
        var secondStarted = false;
        var second = cache.RefreshAsync(_ => {
            secondStarted = true;
            return Task.FromResult(Snapshot(4, Target, 7));
        }, default);
        Assert.False(secondStarted);
        finish.SetResult(Snapshot(3, Target, 6));
        Assert.Equal(3, (await first).EncVersions(Source).S101!.Edition);
        Assert.Equal(4, (await second).EncVersions(Source).S101!.Edition);
        Assert.True(secondStarted);
        Assert.Equal(4, cache.Read().EncVersions(Source).S101!.Edition);
    }

    /// <summary>Ambiguous ENC mappings are rejected while standalone S-101 products remain supported.</summary>
    [Fact]
    public void MappingDoesNotInferLinksOrChooseAnAmbiguousTarget() {
        var source = Entry("F101", Source, "S-101", 3, 5);
        var unlinked = new S128CatalogueSnapshot([source], []);
        Assert.Null(unlinked.EncVersions(Source).S57);
        Assert.Throws<ProductMappingIntegrityException>(() => new S128CatalogueSnapshot([source, Entry("F057", Target, "S-57", 6, 2)], []));
        Assert.Throws<ProductMappingIntegrityException>(() => new S128CatalogueSnapshot([
            source, Entry("F057", Target, "S-57", 6, 2, Mapping), Entry("F058", "DKOTHER", "S-57", 7, 0, Mapping)
        ], []));
        Assert.Throws<ProductMappingIntegrityException>(() => new S128CatalogueSnapshot([source, Entry("F102", Source, "S-101", 4, 0)], []));
    }

    /// <summary>Each specification has its own Surface geometry with distinct dataset names.</summary>
    [Fact]
    public void FootprintsAreScopedBySpecification() {
        var snapshot = new S128CatalogueSnapshot([
            Entry("F101", Source, "S-101", 3, 5), Entry("F102", "102DK001", "S-102", 2, 0)
        ], [new(Source, "S-101", "enc rectangle", "enc footprint"), new("102DK001", "S-102", "bathy rectangle", "bathy footprint")]);

        Assert.Equal("enc footprint", snapshot.Boundary(Source, "S-101"));
        Assert.Equal("bathy footprint", snapshot.Boundary("102dk001", "S-102"));
        Assert.Null(snapshot.Boundary(Source, "S-57"));
        Assert.Null(snapshot.Boundary("UNKNOWN", "S-102"));
    }

    [Fact]
    public void MapMembersKeepMetadataAndPrimaryGeometryInTheSameObservation() {
        var source = Entry("F101", Source, "S-101", 3, 5);
        source.Product.specificUsage = 4;
        source.Product.optimumDisplayScale = 90000;
        var snapshot = new S128CatalogueSnapshot([
            source, Entry("F057", Target, "S-57", 6, 2, Mapping)
        ], [new(Source, "S-101", "rectangle", "footprint"), new(Target, "S-57", "peer rectangle", null)]);
        var rows = snapshot.MapMembers();
        var primary = Assert.Single(rows, row => row.Member.DatasetName == Source);
        Assert.Equal("rectangle", primary.Aoi);
        Assert.Equal(4, primary.SpecificUsage);
        Assert.Equal(90000L, primary.OptimumDisplayScale);
        Assert.Null(Assert.Single(rows, row => row.Member.DatasetName == Target).Aoi);
    }

    private static S128CatalogueSnapshot Snapshot(int sourceEdition, string target, int targetEdition) => new([
        Entry("F101", Source, "S-101", sourceEdition, 5), Entry("F057", target, "S-57", targetEdition, 2, Mapping)
    ], [new(Source, "S-101", "rectangle", "footprint")]);

    private static ElectronicProductCatalogueEntry Entry(string id, string name, string specification, int edition, int update, string? bindings = null) => new(id, new ElectronicProduct {
        datasetName = name, productSpecification = new productSpecification { name = specification }, editionNumber = edition, updateNumber = update
    }, bindings);

    private sealed class TestClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        internal void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }
}
