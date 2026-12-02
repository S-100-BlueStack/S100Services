using System.Collections;
using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using ArcGIS.Core.Internal.Geometry;
using S100FC;
using S100FC.ProductCatalogue;
using S100FC.ProductCatalogue.CatalogueMapping;
using S100FC.S128.FeatureTypes;

namespace ProductCatalogueAPI.Catalogue;

/// <summary>Reads only S-128 surface rows. The API connection account requires SELECT access only.</summary>
internal sealed class S128SurfaceCatalogue : IS128Catalogue, IDisposable
{
    private readonly SingleThreadTaskScheduler _lane;
    private readonly Func<Geodatabase> _connect;
    private string _surfaceName = string.Empty;
    private volatile CatalogueSnapshot _current = new([], ElectronicProductMappingIndex.Empty);

    private S128SurfaceCatalogue(Func<Geodatabase> connect, string lane) {
        _connect = connect;
        _lane = new(lane);
    }

    /// <summary>Initializes CoreHost on the STA lane and verifies that the S-128 surface can be read.</summary>
    internal static async Task<S128SurfaceCatalogue> OpenAsync(Func<Geodatabase> connect, string lane) {
        var reader = new S128SurfaceCatalogue(connect, lane);
        try {
            await reader.Dispatch(() => {
                ArcGIS.Core.Hosting.Host.Initialize(ArcGIS.Core.Hosting.Host.LicenseProductCode.ArcGISPro);
                using var database = connect();
                var definitions = database.GetDefinitions<FeatureClassDefinition>();
                try {
                    var surfaces = definitions.Select(d => d.GetName())
                        .Where(name => name.Split('.')[^1].Equals("surface", StringComparison.OrdinalIgnoreCase)).ToArray();
                    var s100Surfaces = surfaces.Where(name => name.EndsWith(".s100.surface", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("s100.surface", StringComparison.OrdinalIgnoreCase)).ToArray();
                    reader._surfaceName = s100Surfaces.Length == 0 ? surfaces.Single() : s100Surfaces.Single();
                }
                finally {
                    foreach (var definition in definitions)
                        definition.Dispose();
                }
                using var surface = database.OpenDataset<FeatureClass>(reader._surfaceName);
                reader.ReadSnapshot(surface, CancellationToken.None);
                return true;
            }, CancellationToken.None);
            return reader;
        }
        catch {
            reader.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public ElectronicProduct? ElectronicProduct(string name, string? specification = null) =>
        _current.Entries.Select(e => e.Product).FirstOrDefault(p => Matches(p, name, specification));

    /// <inheritdoc/>
    public ElectronicProduct? ResolveExportProduct(string name) => _current.Mapping.ResolveByDatasetName(name);

    /// <inheritdoc/>
    public IReadOnlyList<ElectronicProduct> GetMappedElectronicProducts(string name, string specification) => _current.Mapping.GetMapped(name, specification);

    /// <inheritdoc/>
    public Task<ElectronicProductVersion?> ReadElectronicProductVersionAsync(string datasetName, string specification, CancellationToken token) =>
        ReadAsync(surface => Version(ReadSnapshot(surface, token), datasetName, specification), token);

    /// <inheritdoc/>
    public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadPublicationVersionsAsync(string source, string target, CancellationToken token) =>
        ReadAsync(surface => {
            var snapshot = ReadSnapshot(surface, token);
            return (Version(snapshot, source, "S101"), Version(snapshot, target, "S57"));
        }, token);

    /// <inheritdoc/>
    public Task<(ElectronicProductVersion? S101, ElectronicProductVersion? S57)> ReadMappedEncVersionsAsync(string source, CancellationToken token) =>
        ReadAsync(surface => {
            var snapshot = ReadSnapshot(surface, token);
            var mapped = snapshot.Mapping.GetMapped(source, "S57", "S101");
            return mapped switch {
                [] => (Version(snapshot, source, "S101"), null),
                [var target] when target.datasetName is { } name && Version(snapshot, name, "S57") is { } member =>
                    (Version(snapshot, source, "S101"), member),
                _ => (null, null)
            };
        }, token);

    private static ElectronicProductVersion? Version(CatalogueSnapshot snapshot, string datasetName, string specification) {
        var product = snapshot.Entries.Select(e => e.Product).SingleOrDefault(p => Matches(p, datasetName, specification));
        return product is null ? null : new(product.datasetName!.Trim(), product.editionNumber, product.updateNumber);
    }

    /// <inheritdoc/>
    public Task<Dictionary<string, string>> GetDatasetAOIs(string specification, CancellationToken token = default) =>
        ReadAsync(surface => {
            var rectangles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ReadSnapshot(surface, token, (product, feature) => {
                if (Specification(product.productSpecification?.name) != Specification(specification))
                    return;
                var shape = feature.GetShape();
                if (shape is null || shape.IsEmpty || shape.SpatialReference is null)
                    return;
                var wgs84 = shape.SpatialReference.Wkid == SpatialReferences.WGS84.Wkid ? shape : GeometryEngine.Instance.Project(shape, SpatialReferences.WGS84);
                var extent = wgs84.Extent;
                rectangles.Add(product.datasetName!.Trim(), PolygonBuilder.CreatePolygon([
                    new Coordinate2D(extent.XMin, extent.YMin), new Coordinate2D(extent.XMax, extent.YMin),
                    new Coordinate2D(extent.XMax, extent.YMax), new Coordinate2D(extent.XMin, extent.YMax),
                    new Coordinate2D(extent.XMin, extent.YMin)
                ], SpatialReferences.WGS84).ToJson());
            });
            return rectangles;
        }, token);

    /// <inheritdoc/>
    public Task<string> GetDatasetBoundary(string datasetName, CancellationToken token = default) =>
        ReadAsync(surface => {
            string? boundary = null;
            ReadSnapshot(surface, token, (product, feature) => {
                if (Matches(product, datasetName, "S101"))
                    boundary = feature.GetShape()?.ToJson();
            });
            return boundary ?? throw new InvalidOperationException("The S-101 surface has no geometry.");
        }, token);

    /// <inheritdoc/>
    public IEnumerator<string> GetEnumerator() => _current.Entries.Select(e => e.Product.datasetName!).Distinct(StringComparer.OrdinalIgnoreCase).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public void Dispose() => _lane.Dispose();

    private CatalogueSnapshot ReadSnapshot(FeatureClass surface, CancellationToken token, Action<ElectronicProduct, Feature>? readShape = null) {
        var entries = ElectronicProductSurfaceRows.Read(surface, token, readShape);
        return _current = new(entries.OrderBy(e => Specification(e.Product.productSpecification?.name) == "S101" ? 0 : 1).ToArray(),
            ElectronicProductMappingIndex.Create(entries));
    }

    private Task<T> ReadAsync<T>(Func<FeatureClass, T> action, CancellationToken token) => Dispatch(() => {
        using var database = _connect();
        using var surface = database.OpenDataset<FeatureClass>(_surfaceName);
        return action(surface);
    }, token);

    private Task<T> Dispatch<T>(Func<T> action, CancellationToken token) =>
        Task.Factory.StartNew(action, token, TaskCreationOptions.DenyChildAttach, _lane);

    private static bool Matches(ElectronicProduct product, string name, string? specification) =>
        string.Equals(product.datasetName?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) &&
        (specification is null || Specification(product.productSpecification?.name) == Specification(specification));

    private static string Specification(string? name) => name?.Replace("-", "", StringComparison.Ordinal).Trim().ToUpperInvariant() ?? "";

    private sealed record CatalogueSnapshot(ElectronicProductCatalogueEntry[] Entries, ElectronicProductMappingIndex Mapping);
}
