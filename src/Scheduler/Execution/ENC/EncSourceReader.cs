using ArcGIS.Core.Data;
using S100FC.ProductCatalogue;

namespace ProductCatalogue.Scheduler.Execution.ENC;

/// <summary>Owns the shared read-only catalogue used by ENC detection and snapshot preparation.</summary>
/// <param name="configuration">Effective configuration of the source catalogue and archive profiling.</param>
internal sealed class EncSourceReader(IConfiguration configuration) : IDisposable
{
    private IProductManager? _manager;

    /// <summary>Gets the initialized source catalogue without opening a second ArcGIS connection.</summary>
    /// <exception cref="InvalidOperationException">The source reader has not been initialized.</exception>
    internal IElectronicProductManager Catalogue => _manager?.ElectronicProductManager ?? throw new InvalidOperationException("The ENC source reader is unavailable.");

    /// <summary>Initializes the read-only S-128 catalogue and the source connections registered there.</summary>
    internal async Task InitializeAsync() {
        EncDetectionPerformance.Configure(configuration[EncDetectionPerformance.ConfigurationKey]);
        var path = configuration["Connections:S128Connection"];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Configure the Scheduler's read-only S-128 connection.");
        var uri = new Uri(path);
        _manager = await ProductManagerGDB.CreateInstanceAsync(() =>
            string.Equals(Path.GetExtension(path), ".gdb", StringComparison.OrdinalIgnoreCase)
                ? new Geodatabase(new FileGeodatabaseConnectionPath(uri))
                : new Geodatabase(new DatabaseConnectionFile(uri)), "Scheduler");
    }

    /// <inheritdoc/>
    public void Dispose() => (_manager as IDisposable)?.Dispose();
}
