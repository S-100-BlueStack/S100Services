using System.Diagnostics;
using DataCatalague.Api.Repositories;

namespace DataCatalague.Api.Services;

/// <summary>Coalesces Workspace geometry and package reads on the existing ArcGIS thread.</summary>
public sealed class WorkspacePackageReadBatcher(
    ArcGisDispatcher dispatcher, DispatchRepository coverage, PackageRepository packages) : IDisposable
{
    // Both read types use the same bounded window so Workspace details do not open
    // a second coverage scope while package membership reads are being collected.
    private const int MaximumBatchSize = 4;
    private static readonly TimeSpan CollectionWindow = TimeSpan.FromMilliseconds(6);

    private readonly object _gate = new();
    private List<PendingRead> _pending = [];
    private long _generation;
    private bool _disposed;

    internal sealed record ReadResult(
        IReadOnlyList<WorkspacePackageRow> Items,
        int TotalCount,
        int BatchSize,
        double BatchWaitMs,
        double ArcGisQueueWaitMs,
        double WorkspaceScopeMs,
        double WorkspaceGeometryMs,
        double PackageScopeMs,
        double SpatialQueryMs,
        double PackageHydrationMs,
        int SpatialQueryCount,
        int AoiHydrationAttempts);

    internal sealed record GeometryResult(
        string EsriJson,
        string? Owner,
        int BatchSize,
        double BatchWaitMs,
        double ArcGisQueueWaitMs,
        double WorkspaceScopeMs,
        double WorkspaceGeometryMs,
        double SerializationMs);

    private sealed class PendingRead(
        string geometryReference, CancellationToken cancellationToken,
        string pipelineId, int page = 0, int pageSize = 0, bool includeAoi = true)
    {
        internal string GeometryReference { get; } = geometryReference;
        internal CancellationToken CancellationToken { get; } = cancellationToken;
        internal string PipelineId { get; } = pipelineId;
        internal int Page { get; } = page;
        internal int PageSize { get; } = pageSize;
        internal bool IncludeAoi { get; } = includeAoi;
        internal bool IsGeometryOnly => this.Page == 0;
        internal long EnqueuedAt { get; } = Stopwatch.GetTimestamp();
        internal TaskCompletionSource<BatchOutcome> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed record BatchOutcome(ReadResult? Page, GeometryResult? Geometry, Exception? Error);

    internal async Task<ReadResult> ReadAsync(
        string pipelineId, string geometryReference, int page, int pageSize, CancellationToken cancellationToken, bool includeAoi = true) {
        var outcome = await this.EnqueueAsync(new PendingRead(geometryReference, cancellationToken, pipelineId, page, pageSize, includeAoi)).ConfigureAwait(false);
        return outcome.Page!;
    }

    internal async Task<GeometryResult> ReadGeometryAsync(string pipelineId, string geometryReference, CancellationToken cancellationToken) {
        var outcome = await this.EnqueueAsync(new PendingRead(geometryReference, cancellationToken, pipelineId)).ConfigureAwait(false);
        return outcome.Geometry!;
    }

    private async Task<BatchOutcome> EnqueueAsync(PendingRead read) {
        read.CancellationToken.ThrowIfCancellationRequested();
        using var registration = read.CancellationToken.Register(() => read.Completion.TrySetCanceled(read.CancellationToken));
        List<PendingRead>? fullBatch = null;
        long? generationToSchedule = null;
        lock (this._gate) {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            this._pending.Add(read);
            if (this._pending.Count == 1) { generationToSchedule = ++this._generation; }
            if (this._pending.Count == MaximumBatchSize) {
                fullBatch = this._pending;
                this._pending = [];
                ++this._generation;
            }
        }
        if (generationToSchedule is { } generation) { _ = this.FlushAfterWindowAsync(generation); }
        if (fullBatch is not null) { _ = this.ProcessBatchAsync(fullBatch); }
        return await read.Completion.Task.ConfigureAwait(false);
    }

    private async Task FlushAfterWindowAsync(long generation) {
        await Task.Delay(CollectionWindow).ConfigureAwait(false);
        List<PendingRead>? batch = null;
        lock (this._gate) {
            // A full batch may have flushed already; never flush a newer generation.
            if (!this._disposed && generation == this._generation && this._pending.Count > 0) {
                batch = this._pending;
                this._pending = [];
                ++this._generation;
            }
        }
        if (batch is not null) { await this.ProcessBatchAsync(batch).ConfigureAwait(false); }
    }

    private async Task ProcessBatchAsync(IReadOnlyList<PendingRead> batch) {
        var active = batch.Where(read => !read.CancellationToken.IsCancellationRequested).ToArray();
        if (active.Length == 0) { return; }
        var dispatchedAt = Stopwatch.GetTimestamp();
        var queueWaitMs = 0.0;
        try {
            var outcomes = await dispatcher.ExecuteAsync(() => {
                queueWaitMs = Stopwatch.GetElapsedTime(dispatchedAt).TotalMilliseconds;
                return this.ReadOnArcGisThread(active, queueWaitMs, dispatchedAt);
            }).ConfigureAwait(false);
            for (var index = 0; index < active.Length; index++) {
                var read = active[index];
                if (read.CancellationToken.IsCancellationRequested) {
                    read.Completion.TrySetCanceled(read.CancellationToken);
                }
                else if (outcomes[index].Error is { } exception) { read.Completion.TrySetException(exception); }
                else { read.Completion.TrySetResult(outcomes[index]); }
            }
        }
        catch (Exception exception) {
            // A failed coverage scope affects every reader; failures opening only the
            // package scope are isolated inside ReadOnArcGisThread.
            foreach (var read in active) {
                if (read.CancellationToken.IsCancellationRequested) { read.Completion.TrySetCanceled(read.CancellationToken); }
                else { read.Completion.TrySetException(exception); }
            }
        }
    }

    private IReadOnlyList<BatchOutcome> ReadOnArcGisThread(
        IReadOnlyList<PendingRead> reads, double queueWaitMs, long dispatchedAt) {
        // Reuse a polygon when a details request and membership request for the
        // same Workspace reach the same batch. Never expose ArcGIS objects outside STA.
        var referenceIndices = new Dictionary<(string GeometryReference, string PipelineId), int>();
        var byReference = reads.GroupBy(read => (read.GeometryReference, read.PipelineId))
            .ToDictionary(group => group.Key, group => group.ToArray());
        var geometryReads = new List<WorkspaceGeometryRead>();
        var geometryIndices = new int[reads.Count];
        for (var index = 0; index < reads.Count; index++) {
            var read = reads[index];
            var key = (read.GeometryReference, read.PipelineId);
            if (!referenceIndices.TryGetValue(key, out var geometryIndex)) {
                geometryIndex = geometryReads.Count;
                referenceIndices.Add(key, geometryIndex);
                // One canceled consumer must not abort geometry needed by another.
                // Shared reads still validate each caller's cancellation separately.
                var consumers = byReference[key];
                var token = consumers.Length > 1 ? CancellationToken.None : read.CancellationToken;
                var ownerPipelineId = consumers.FirstOrDefault(consumer => consumer.IsGeometryOnly)?.PipelineId;
                geometryReads.Add(new(read.GeometryReference, token, ownerPipelineId));
            }
            geometryIndices[index] = geometryIndex;
        }

        var geometryResults = coverage.ReadWorkspaceGeometryBatch(geometryReads, out var workspaceScopeMs);
        var queries = new List<WorkspacePackagePageQuery>();
        var queryIndices = new int[reads.Count];
        Array.Fill(queryIndices, -1);
        for (var index = 0; index < reads.Count; index++) {
            var read = reads[index];
            var geometryResult = geometryResults[geometryIndices[index]];
            if (read.CancellationToken.IsCancellationRequested || read.IsGeometryOnly
                || geometryResult.Geometry is null || geometryResult.Error is not null) { continue; }
            queryIndices[index] = queries.Count;
            queries.Add(new(read.PipelineId, geometryResult.Geometry, read.Page, read.PageSize, read.CancellationToken, read.IncludeAoi));
        }

        IReadOnlyList<WorkspacePackagePageReadResult> packageResults = [];
        var packageScopeMs = 0.0;
        Exception? packageScopeError = null;
        if (queries.Count > 0) {
            try { packageResults = packages.ReadWorkspacePackagePages(queries, out packageScopeMs); }
            catch (Exception exception) { packageScopeError = exception; }
        }

        var results = new BatchOutcome[reads.Count];
        for (var index = 0; index < reads.Count; index++) {
            var read = reads[index];
            var geometryResult = geometryResults[geometryIndices[index]];
            if (read.CancellationToken.IsCancellationRequested) {
                results[index] = new(null, null, new OperationCanceledException(read.CancellationToken));
            }
            else if (geometryResult.Error is { } geometryError) {
                results[index] = new(null, null, geometryError);
            }
            else if (read.IsGeometryOnly && geometryResult.OwnerError is { } ownerError) {
                results[index] = new(null, null, ownerError);
            }
            else if (read.IsGeometryOnly) {
                var serialization = Stopwatch.StartNew();
                try {
                    var json = geometryResult.Geometry!.ToJson();
                    results[index] = new(null, new GeometryResult(
                        json, geometryResult.Owner, reads.Count,
                        Stopwatch.GetElapsedTime(read.EnqueuedAt, dispatchedAt).TotalMilliseconds,
                        queueWaitMs, workspaceScopeMs, geometryResult.ReadMs, serialization.Elapsed.TotalMilliseconds), null);
                }
                catch (Exception exception) { results[index] = new(null, null, exception); }
            }
            else if (packageScopeError is not null) {
                results[index] = new(null, null, packageScopeError);
            }
            else {
                var queryIndex = queryIndices[index];
                if (queryIndex < 0) {
                    // A request canceled after admission cannot publish a successful page.
                    results[index] = new(null, null, new OperationCanceledException(read.CancellationToken));
                    continue;
                }
                var pageResult = packageResults[queryIndex];
                results[index] = pageResult.Error is { } pageError
                    ? new(null, null, pageError)
                    : new(new ReadResult(
                        pageResult.Items, pageResult.TotalCount, reads.Count,
                        Stopwatch.GetElapsedTime(read.EnqueuedAt, dispatchedAt).TotalMilliseconds,
                        queueWaitMs, workspaceScopeMs, geometryResult.ReadMs, packageScopeMs,
                        pageResult.SpatialQueryMs, pageResult.PackageHydrationMs,
                        pageResult.SpatialQueryCount, pageResult.AoiHydrationAttempts), null, null);
            }
        }
        return results;
    }

    public void Dispose() {
        List<PendingRead> pending;
        lock (this._gate) {
            if (this._disposed) { return; }
            this._disposed = true;
            ++this._generation;
            pending = this._pending;
            this._pending = [];
        }
        foreach (var read in pending) { read.Completion.TrySetException(new ObjectDisposedException(nameof(WorkspacePackageReadBatcher))); }
    }
}
