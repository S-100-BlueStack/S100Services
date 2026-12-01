namespace S100FC.ProductCatalogue.Archive;

/// <summary>Rejects incomplete source archives before any DPC scan result is returned.</summary>
internal static class ArchiveScanRequirements
{
    /// <summary>The geometry-bearing source classes used to resolve product membership.</summary>
    internal static readonly string[] SpatialClasses = ["point", "pointset", "curve", "surface"];
    /// <summary>The associated source tables whose membership comes from incoming spatial bindings.</summary>
    internal static readonly string[] NonSpatialClasses = ["featuretype", "informationtype"];
    /// <summary>Every source class must have a complete archive before DPC returns any changes.</summary>
    internal static readonly string[] Classes = [.. SpatialClasses, .. NonSpatialClasses];

    /// <summary>Fails closed with a safe connection label and class name, without exposing connection contents.</summary>
    /// <param name="connectionLabel">The connection filename, never its contents or credentials.</param>
    /// <param name="className">The required source class or table.</param>
    /// <param name="archiveEnabled">Whether the opened class exposes its archive.</param>
    /// <exception cref="EncSourceArchiveDisabledException">The scan cannot safely compare all source classes.</exception>
    internal static void Verify(string connectionLabel, string className, bool archiveEnabled) {
        if (!archiveEnabled)
            throw new EncSourceArchiveDisabledException(connectionLabel, className);
    }
}

/// <summary>Identifies an archive-disabled source class without exposing connection contents.</summary>
/// <param name="connectionLabel">Safe basename of the source connection.</param>
/// <param name="className">Known ENC source class that requires archive history.</param>
public sealed class EncSourceArchiveDisabledException(string connectionLabel, string className)
    : InvalidOperationException($"Enable archive history for ENC source class '{className}' on '{connectionLabel}' before restarting the scan.") { }
