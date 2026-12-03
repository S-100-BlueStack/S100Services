namespace ProductCatalogueAPI.Catalogue;

/// <summary>Publishes complete snapshots atomically and bounds the age of observations used by requests.</summary>
internal sealed class S128CatalogueCache(TimeProvider clock, TimeSpan maximumAge) : IDisposable
{
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private volatile Observation? _current;

    /// <summary>Whether the cached observation is recent enough to admit new work.</summary>
    internal bool IsAvailable => IsFresh(_current);

    /// <summary>Returns the current complete observation without waiting for ArcGIS or starting another scan.</summary>
    /// <exception cref="CatalogueUnavailableException">The initial observation is missing or its maximum age has elapsed.</exception>
    internal S128CatalogueSnapshot Read() => RequireFresh(_current).Snapshot;

    /// <summary>Serializes refreshes and publishes only a successful, complete, sufficiently recent observation.</summary>
    /// <param name="read">Reads and materializes all catalogue values, normally on the ArcGIS lane.</param>
    /// <param name="token">Cancels the refresh before publication.</param>
    /// <returns>The exact observation produced by this refresh, including when a later refresh replaces it.</returns>
    internal async Task<S128CatalogueSnapshot> RefreshAsync(Func<CancellationToken, Task<S128CatalogueSnapshot>> read, CancellationToken token) {
        await _refresh.WaitAsync(token);
        try {
            // Measure age from the start of the observation rather than the end of a potentially slow read.
            var started = clock.GetTimestamp();
            var snapshot = await read(token);
            token.ThrowIfCancellationRequested();
            var observation = RequireFresh(new(snapshot, started));
            _current = observation;
            return observation.Snapshot;
        }
        finally {
            _refresh.Release();
        }
    }

    private bool IsFresh(Observation? observation) => observation is not null && clock.GetElapsedTime(observation.Started) < maximumAge;

    private Observation RequireFresh(Observation? observation) => IsFresh(observation)
        ? observation! : throw new CatalogueUnavailableException();

    /// <inheritdoc/>
    public void Dispose() => _refresh.Dispose();

    private sealed record Observation(S128CatalogueSnapshot Snapshot, long Started);
}

/// <summary>Catalogue state cannot currently be established; this is not evidence that a dataset was removed or superseded.</summary>
internal sealed class CatalogueUnavailableException() : Exception("The S-128 catalogue snapshot is temporarily unavailable or too old.");
