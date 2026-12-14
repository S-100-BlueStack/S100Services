using System.Collections;
using System.Diagnostics;
using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using ArcGIS.Core.Internal.Geometry;
using S100FC;
using S100FC.ProductCatalogue;
using S100FC.ProductCatalogue.CatalogueMapping;
using S100FC.S128.FeatureTypes;

namespace ProductCatalogueAPI.Catalogue;

/// <summary>Maintains a read-only managed snapshot of S-128 surface rows. The connection account requires SELECT access only.</summary>
internal sealed class S128SurfaceCatalogue : IS128Catalogue, IDisposable
{
    internal static readonly TimeSpan MaximumSnapshotAge = TimeSpan.FromMinutes(65);
    private readonly SingleThreadTaskScheduler _lane;
    private readonly Func<Geodatabase> _connect;
    private readonly S128CatalogueCache _cache = new(TimeProvider.System, MaximumSnapshotAge);
    private string _surfaceName = string.Empty;

    private S128SurfaceCatalogue(Func<Geodatabase> connect, string lane) {
        _connect = connect;
        _lane = new(lane);
    }

    /// <summary>Initializes CoreHost on its STA lane and loads the first complete catalogue before the API starts.</summary>
    internal static async Task<S128SurfaceCatalogue> OpenAsync(Func<Geodatabase> connect, string lane) {
        var reader = new S128SurfaceCatalogue(connect, lane);
        try {
            await reader.Dispatch(() => {
                ArcGIS.Core.Hosting.Host.Initialize(ArcGIS.Core.Hosting.Host.LicenseProductCode.ArcGISPro);
                return true;
            }, CancellationToken.None);
            await reader.RefreshAsync(CancellationToken.None);
            return reader;
        }
        catch {
            reader.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public bool IsAvailable => _cache.IsAvailable;

    /// <inheritdoc/>
    public ElectronicProduct? ElectronicProduct(string name, string? specification = null) => _cache.Read().Product(name, specification);

    /// <inheritdoc/>
    public ElectronicProduct? ResolveExportProduct(string name) => _cache.Read().ResolveExportProduct(name);

    /// <inheritdoc/>
    public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification) => _cache.Read().Mapped(name, specification);

    /// <inheritdoc/>
    public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_cache.Read().Version(datasetName, specification));
    }

    /// <inheritdoc/>
    public async Task<ElectronicProductVersion?> ReadFreshElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) =>
        (await RefreshAsync(token)).Version(datasetName, specification);

    /// <inheritdoc/>
    public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadPublicationVersionsAsync(string source, string target, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var snapshot = _cache.Read();
        return Task.FromResult((snapshot.Version(source, "S101"), snapshot.Version(target, "S57")));
    }

    /// <inheritdoc/>
    public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_cache.Read().EncVersions(source));
    }

    /// <inheritdoc/>
    public async Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadFreshMappedEncVersionsAsync(string source, CancellationToken token) =>
        (await RefreshAsync(token)).EncVersions(source);

    /// <inheritdoc/>
    public Task<bool> HasBathymetricRegistrationAsync(BathymetricRegistrationIdentity identity, CancellationToken token) => Dispatch(() => {
        token.ThrowIfCancellationRequested();
        if (!identity.IsValid()) return false;
        using var database = _connect();
        var surfaceName = FindSurface(database);
        var separator = surfaceName.LastIndexOf('.');
        var attachmentName = separator < 0 ? "attachment" : surfaceName[..(separator + 1)] + "attachment";
        using var surface = database.OpenDataset<FeatureClass>(surfaceName);
        using var attachment = database.OpenDataset<Table>(attachmentName);
        var products = ElectronicProductSurfaceRows.Read(surface, token).Where(row => identity.IsTarget(row.Product)).ToArray();
        return products is [var row] && identity.Matches(row.Product) && identity.HasMarker(attachment, token);
    }, token);

    /// <inheritdoc/>
    public Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_cache.Read().Aois(specification));
    }

    /// <inheritdoc/>
    public Task<string?> GetDatasetBoundary(string datasetName, string specification, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_cache.Read().Boundary(datasetName, specification));
    }

    /// <inheritdoc/>
    public IEnumerator<string> GetEnumerator() => _cache.Read().Names.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Reads all surface identities, versions and geometry once; failed refreshes never replace the previous snapshot.</summary>
    /// <param name="token">Cancels queued or cooperative native work and prevents publishing a cancelled observation.</param>
    /// <returns>The newly published complete managed snapshot.</returns>
    /// <exception cref="CatalogueUnavailableException">A complete, sufficiently fresh snapshot could not be obtained.</exception>
    internal async Task<S128CatalogueSnapshot> RefreshAsync(CancellationToken token) {
        var started = Stopwatch.GetTimestamp();
        try {
            var snapshot = await _cache.RefreshAsync(ReadSurfaceAsync, token);
            Serilog.Log.ForContext<S128SurfaceCatalogue>().Information("S-128 catalogue snapshot refreshed. ProductCount: {ProductCount}. EncPairCount: {EncPairCount}. ElapsedMs: {ElapsedMs:F1}.",
                snapshot.ProductCount, snapshot.EncPairCount, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return snapshot;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) {
            // Provider exceptions can include connection details. Preserve only their type in shared logs.
            Serilog.Log.ForContext<S128SurfaceCatalogue>().Warning("S-128 catalogue refresh failed. FailureType: {FailureType}. ElapsedMs: {ElapsedMs:F1}. Previous complete snapshot retained until its maximum age.",
                exception.GetType().Name, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw new CatalogueUnavailableException();
        }
    }

    private Task<S128CatalogueSnapshot> ReadSurfaceAsync(CancellationToken token) {
        var queued = Stopwatch.GetTimestamp();
        return Dispatch(() => {
            var queueMs = Stopwatch.GetElapsedTime(queued).TotalMilliseconds;
            var started = Stopwatch.GetTimestamp();
            var stage = "Connect";
            double connectionMs = 0, openSurfaceMs = 0;
            try {
                token.ThrowIfCancellationRequested();
                using var database = _connect();
                connectionMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                token.ThrowIfCancellationRequested();
                stage = "OpenSurface";
                var opening = Stopwatch.GetTimestamp();
                if (string.IsNullOrEmpty(_surfaceName))
                    _surfaceName = FindSurface(database);
                using var surface = database.OpenDataset<FeatureClass>(_surfaceName);
                openSurfaceMs = Stopwatch.GetElapsedTime(opening).TotalMilliseconds;
                token.ThrowIfCancellationRequested();
                stage = "ReadSurface";
                var geometries = new List<S128CatalogueSnapshot.DatasetGeometry>();
                var entries = ElectronicProductSurfaceRows.Read(surface, token, (product, feature) => geometries.Add(ReadGeometry(product, feature)));
                token.ThrowIfCancellationRequested();
                return new S128CatalogueSnapshot(entries, geometries);
            }
            finally {
                Serilog.Log.ForContext<S128SurfaceCatalogue>().Debug("S-128 surface refresh ended. Stage: {Stage}. QueueMs: {QueueMs:F1}. ConnectionMs: {ConnectionMs:F1}. OpenSurfaceMs: {OpenSurfaceMs:F1}. TotalMs: {TotalMs:F1}. RequestCancelled: {RequestCancelled}.",
                    stage, queueMs, connectionMs, openSurfaceMs, Stopwatch.GetElapsedTime(queued).TotalMilliseconds, token.IsCancellationRequested);
            }
        }, token);
    }

    private static string FindSurface(Geodatabase database) {
        var definitions = database.GetDefinitions<FeatureClassDefinition>();
        try {
            var surfaces = definitions.Select(definition => definition.GetName())
                .Where(name => name.Split('.')[^1].Equals("surface", StringComparison.OrdinalIgnoreCase)).ToArray();
            var s100Surfaces = surfaces.Where(name => name.EndsWith(".s100.surface", StringComparison.OrdinalIgnoreCase)
                || name.Equals("s100.surface", StringComparison.OrdinalIgnoreCase)).ToArray();
            return s100Surfaces.Length == 0 ? surfaces.Single() : s100Surfaces.Single();
        }
        finally {
            foreach (var definition in definitions)
                definition.Dispose();
        }
    }

    private static S128CatalogueSnapshot.DatasetGeometry ReadGeometry(ElectronicProduct product, Feature feature) {
        var specification = product.productSpecification?.name;
        var shape = feature.GetShape();
        var boundary = shape is { IsEmpty: false } && S128CatalogueSnapshot.NormalizeSpecification(specification) is ("S101" or "S102")
            ? shape.ToJson() : null;
        string? aoi = null;
        if (shape is not null && !shape.IsEmpty && shape.SpatialReference is not null) {
            var wgs84 = shape.SpatialReference.Wkid == SpatialReferences.WGS84.Wkid ? shape : GeometryEngine.Instance.Project(shape, SpatialReferences.WGS84);
            var extent = wgs84.Extent;
            aoi = PolygonBuilder.CreatePolygon([
                new Coordinate2D(extent.XMin, extent.YMin), new Coordinate2D(extent.XMax, extent.YMin),
                new Coordinate2D(extent.XMax, extent.YMax), new Coordinate2D(extent.XMin, extent.YMax),
                new Coordinate2D(extent.XMin, extent.YMin)
            ], SpatialReferences.WGS84).ToJson();
        }
        return new(product.datasetName!, specification, aoi, boundary);
    }

    private Task<T> Dispatch<T>(Func<T> action, CancellationToken token) =>
        Task.Factory.StartNew(action, token, TaskCreationOptions.DenyChildAttach, _lane);

    /// <inheritdoc/>
    public void Dispose() {
        _lane.Dispose();
        _cache.Dispose();
    }
}
