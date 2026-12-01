using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.Locking;
using ProductCatalogueAPI.Services.Operations;
using ProductCatalogue.Scheduler.Execution;
using S100FC;
using S100FC.ProductCatalogue;
using S100FC.Topology;
using S100FC.YAML;
using System.Reflection;
using TestProductCatalogueAPI.Unit.Detection;
using YamlDataset = S100FC.YAML.Dataset;
using ProductCatalogueAPI.Services.Detection;


namespace TestProductCatalogueAPI;

internal sealed class DpcRunFixture
{
    internal const string Source = "101DK001";
    internal const string S57 = "DK001";
    internal static DateTime Utc(int hour) => new(2026, 11, 24, hour, 0, 0, DateTimeKind.Utc);
    internal InMemoryProductRepository Workflow { get; } = new();
    internal DpcClock Clock { get; } = new() { Now = Utc(10) };
    internal DpcLocks Locks { get; } = new();
    internal DpcMemoryPackages Packages { get; }
    internal IProductManager Manager { get; }
    internal int PublicationCalls { get; private set; }
    internal HashSet<Guid> PublishedPackageIds { get; } = [];
    private DpcRunFixture() {
        Packages = new(Workflow, Clock);
        var catalogue = DpcProxy<IElectronicProductManager>.Create((method, args) => {
            if (method.Name != nameof(IElectronicProductManager.PublishAcceptedEncPackageAsync))
                throw new NotSupportedException(method.Name);
            PublicationCalls++;
            PublishedPackageIds.Add(((EncPackagePublication)args[0]!).PackageId);
            return Task.CompletedTask;
        });
        Manager = DpcProxy<IProductManager>.Create((method, _) => method.Name == "get_ElectronicProductManager"
            ? catalogue : throw new NotSupportedException(method.Name));
    }
    internal async Task<ProductExportTrackRecord> TrackAsync(ProductSpecification specification) =>
        (await Workflow.GetTrackAsync(specification == ProductSpecification.S101 ? Source : S57, specification))!;
    internal static Task<DpcRunFixture> CreateAsync() => Task.FromResult(new DpcRunFixture());
    internal static async Task<DpcRunFixture> CreatedPackageAsync() {
        var fixture = new DpcRunFixture();
        foreach (var (name, specification, published) in new[] {
            (Source, ProductSpecification.S101, 0), (S57, ProductSpecification.S57, 4)
        }) {
            var member = await fixture.Workflow.GetOrCreateTrackAsync(name, specification, ExportEngineKind.IsoIec8211, published, 0);
            await fixture.Workflow.BeginExportAsync(member.Id, published + 1, 0, "test", Utc(10));
            await fixture.Workflow.SetStateAsync(member.Id, ProductState.ReadyForDistribution, "test", Utc(10));
        }
        fixture.Packages.Active[Source] = new EncPackage { Id = Guid.NewGuid(), SourceDatasetName = Source, S57DatasetName = S57,
            ScanFromUtc = Utc(8), DetectedAtUtc = Utc(10), DatasetYaml = "fixture snapshot", SummaryYaml = "fixture summary" };
        return fixture;
    }
}

public class DpcProxy<T> : DispatchProxy where T : class
{
    private Func<MethodInfo, object?[], object?> _invoke = null!;
    public static T Create(Func<MethodInfo, object?[], object?> invoke) {
        var proxy = DispatchProxy.Create<T, DpcProxy<T>>();
        ((DpcProxy<T>)(object)proxy)._invoke = invoke;
        return proxy;
    }
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _invoke(targetMethod!, args ?? []);
}

internal sealed class DpcClock : TimeProvider
{
    internal DateTime Now { get; set; }
    public override DateTimeOffset GetUtcNow() => new(Now);
}

internal sealed class DpcLocks : IDatasetLockService
{
    internal Action<string>? OnAcquire { get; set; }
    internal HashSet<string> Busy { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Task<IAsyncDisposable?> TryAcquireAsync(string datasetName, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        OnAcquire?.Invoke(datasetName);
        return Task.FromResult<IAsyncDisposable?>(Busy.Contains(datasetName) ? null : new Handle());
    }
    private sealed class Handle : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
}

/// <summary>Archive windows use the production endpoint composer, including intermediate changes that later revert.</summary>
internal sealed class DpcMemoryPackages(InMemoryProductRepository workflows, DpcClock clock) : IEncPackageRepository
{
    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> GetSourceNamesBeforeBaselineAsync(DateTime baselineUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(Active.Values.Where(package => package.ScanFromUtc < baselineUtc).Select(package => package.SourceDatasetName).ToArray());

    /// <inheritdoc/>
    public Task RebaseReplayAsync(DateTime baselineUtc, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var source in Replay.Keys.ToArray())
            if (Replay[source] < baselineUtc) { Replay[source] = baselineUtc; SnapshotAttempts.Remove(source); }
        foreach (var source in SnapshotAttempts.Keys.ToArray())
            if (SnapshotAttempts[source] < baselineUtc) SnapshotAttempts.Remove(source);
        return Task.CompletedTask;
    }

    internal Dictionary<string, string> AcknowledgedYaml { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Task<string?> GetAcknowledgedSourceYamlAsync(string sourceName, CancellationToken cancellationToken = default) => Task.FromResult(AcknowledgedYaml.GetValueOrDefault(sourceName));
    internal Dictionary<string, DateTime> Acknowledged { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Task<IReadOnlyDictionary<string, DateTime>> GetFailureAcknowledgementBoundsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTime>>(new Dictionary<string, DateTime>(Acknowledged));

    internal Dictionary<string, DateTime> SnapshotAttempts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Task<IReadOnlyDictionary<string, DateTime>> GetSnapshotAttemptBoundsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTime>>(new Dictionary<string, DateTime>(SnapshotAttempts));
    public async Task MarkSnapshotAttemptAsync(string sourceDatasetName, DateTime scanFromUtc, DateTime attemptedThroughUtc, CancellationToken cancellationToken = default) {
        await MarkReplayAsync(sourceDatasetName, scanFromUtc, cancellationToken);
        if (!SnapshotAttempts.TryGetValue(sourceDatasetName, out var previous) || previous < attemptedThroughUtc)
            SnapshotAttempts[sourceDatasetName] = attemptedThroughUtc;
    }
    internal Dictionary<string, EncPackage> Active { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, DateTime> Replay { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, string> Delivery { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal int PairedDiscards { get; private set; }
    internal CancellationTokenSource? CancelAfterDiscard { get; set; }
    public Task<EncPackage?> GetByIdAsync(Guid packageId, CancellationToken cancellationToken = default) => Task.FromResult(Active.Values.SingleOrDefault(p => p.Id == packageId));
    public Task<IReadOnlyDictionary<string, EncPackage>> GetActiveAsync(IEnumerable<string> sourceDatasetNames, CancellationToken cancellationToken = default, bool includeSourceYaml = true) =>
        Task.FromResult<IReadOnlyDictionary<string, EncPackage>>(Active.Where(p => sourceDatasetNames.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase));
    public Task<DateTime?> GetReplayFromUtcAsync(CancellationToken cancellationToken = default) => Task.FromResult(Replay.Count == 0 ? null : (DateTime?)Replay.Values.Min());
    public Task<IReadOnlyDictionary<string, DateTime>> GetReplayBoundsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, DateTime>>(new Dictionary<string, DateTime>(Replay));
    public Task MarkReplayAsync(string sourceDatasetName, DateTime scanFromUtc, CancellationToken cancellationToken = default) { Replay[sourceDatasetName] = Replay.TryGetValue(sourceDatasetName, out var old) && old < scanFromUtc ? old : scanFromUtc; return Task.CompletedTask; }
    public Task ClearReplayAsync(string sourceDatasetName, CancellationToken cancellationToken = default) { Replay.Remove(sourceDatasetName); SnapshotAttempts.Remove(sourceDatasetName); return Task.CompletedTask; }
    public Task RetireReplayAsync(string sourceDatasetName, DateTime expectedScanFromUtc, CancellationToken cancellationToken = default) {
        if (Replay.TryGetValue(sourceDatasetName, out var current) && current == expectedScanFromUtc) { Replay.Remove(sourceDatasetName); SnapshotAttempts.Remove(sourceDatasetName); }
        return Task.CompletedTask;
    }
    public Task<bool> TryCreateAsync(EncPackage package, CancellationToken cancellationToken = default) { cancellationToken.ThrowIfCancellationRequested(); var added = Active.TryAdd(package.SourceDatasetName, package); if (added && Replay.TryGetValue(package.SourceDatasetName, out var bound) && bound >= package.ScanFromUtc) { Replay.Remove(package.SourceDatasetName); SnapshotAttempts.Remove(package.SourceDatasetName); } return Task.FromResult(added); }
    public async Task<bool> TryCreatePendingAsync(EncPackage package, CancellationToken cancellationToken = default) {
        foreach (var (name, spec) in new[] { (package.SourceDatasetName, ProductSpecification.S101), (package.S57DatasetName, ProductSpecification.S57) }) {
            var track = await workflows.GetTrackAsync(name, spec, cancellationToken);
            if (track is null || track.IsManuallyFrozen || track.State is not (ProductState.Idle or ProductState.ChangesDetected) || track.CandidateEdition.HasValue || track.CandidateUpdate.HasValue) return false;
        }
        if (!await TryCreateAsync(package, cancellationToken)) return false;
        return await TryQueueMissingMembersAsync(package.Id, package.DetectedAtUtc, cancellationToken);
    }
    public async Task<IReadOnlyList<string>> GetIncompleteSourceNamesAsync(CancellationToken cancellationToken = default) {
        var names = new List<string>();
        foreach (var package in Active.Values) {
            var s101 = await workflows.GetTrackAsync(package.SourceDatasetName, ProductSpecification.S101, cancellationToken);
            var s57 = await workflows.GetTrackAsync(package.S57DatasetName, ProductSpecification.S57, cancellationToken);
            if ((!package.S101Discarded && (s101 is null || s101.State is ProductState.Idle or ProductState.ChangesDetected or ProductState.Exporting or ProductState.Validating)) ||
                (!package.S57Discarded && (s57 is null || s57.State is ProductState.Idle or ProductState.ChangesDetected or ProductState.Exporting or ProductState.Validating))) names.Add(package.SourceDatasetName);
        }
        return names;
    }
    public async Task<bool> TryQueueMissingMembersAsync(Guid packageId, DateTime nowUtc, CancellationToken cancellationToken = default) {
        if (!await CanRefreshAsync(packageId, cancellationToken)) return false;
        var package = (await GetByIdAsync(packageId, cancellationToken))!;
        if (package.S57Discarded || package.S101Discarded) return false;
        foreach (var (name, spec) in new[] { (package.SourceDatasetName, ProductSpecification.S101), (package.S57DatasetName, ProductSpecification.S57) }) {
            var track = (await workflows.GetTrackAsync(name, spec, cancellationToken))!;
            if (track.State is not (ProductState.Idle or ProductState.ChangesDetected) || track.CandidateEdition.HasValue) continue;
            track.CandidatePreviousState ??= track.State;
            await workflows.SetStateAsync(track.Id, ProductState.ChangesDetected, "system", nowUtc, cancellationToken: cancellationToken);
            await MarkReplayAsync(package.SourceDatasetName, package.ScanFromUtc, cancellationToken);
        }
        return true;
    }
    public Task SetErrorAsync(Guid packageId, string message, CancellationToken cancellationToken = default) { Active.Values.Single(p => p.Id == packageId).ErrorMessage = message; return Task.CompletedTask; }
    public Task DiscardAsync(string datasetName, ProductSpecification specification, CancellationToken cancellationToken = default, bool preserveScanBound = false) => throw new InvalidOperationException("The detector must discard both members atomically.");
    public Task<EncPackageDiscardResult> TryDiscardPackageAsync(Guid expectedPackageId, string actor, DateTime nowUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public async Task<bool> CanRefreshAsync(Guid expectedPackageId, CancellationToken cancellationToken = default) {
        var package = await GetByIdAsync(expectedPackageId, cancellationToken);
        if (package is null || package.ErrorMessage == EncPackageFailureRules.SendFailureMessage) return false;
        foreach (var (name, spec) in new[] { (package.SourceDatasetName, ProductSpecification.S101), (package.S57DatasetName, ProductSpecification.S57) }) {
            var track = await workflows.GetTrackAsync(name, spec, cancellationToken);
            if (track is null || track.IsManuallyFrozen || track.State is ProductState.Exporting or ProductState.Validating or ProductState.InTransit) return false;
            if (Delivery.TryGetValue(name, out var status) && status != "NotDelivered" && !(status == "Rejected" && track.State == ProductState.Rejected)) return false;
        }
        return true;
    }
    public async Task<EncPackageDiscardResult> TryDiscardForRefreshAsync(Guid expectedPackageId, DateTime nowUtc, CancellationToken cancellationToken = default) {
        if (!await CanRefreshAsync(expectedPackageId, cancellationToken)) return new(EncPackageDiscardStatus.Conflict, []);
        var package = (await GetByIdAsync(expectedPackageId, cancellationToken))!;
        foreach (var (name, spec) in new[] { (package.SourceDatasetName, ProductSpecification.S101), (package.S57DatasetName, ProductSpecification.S57) }) {
            var track = (await workflows.GetTrackAsync(name, spec, cancellationToken))!;
            if (track.CandidateEdition.HasValue || track.State is ProductState.Error or ProductState.Rejected)
                await workflows.DiscardCandidateAsync(track.Id, "system", clock.Now, cancellationToken);
            else if (track.State == ProductState.ChangesDetected) {
                track.State = ProductCandidateRecovery.RestoredState(track.CandidatePreviousState);
                track.CandidatePreviousState = null;
            }
            Delivery.Remove(name); // Test boundary models a new exact revision; SQL preserves the old evidence.
        }
        Active.Remove(package.SourceDatasetName);
        await MarkReplayAsync(package.SourceDatasetName, package.ScanFromUtc, cancellationToken);
        PairedDiscards++;
        CancelAfterDiscard?.Cancel();
        return new(EncPackageDiscardStatus.Discarded, []);
    }
}

