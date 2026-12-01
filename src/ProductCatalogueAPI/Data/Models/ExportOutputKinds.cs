namespace ProductCatalogueAPI.Data.Models;

/// <summary>
/// Identifies the independently versioned product output managed by an export track.
/// </summary>
public enum ProductSpecification
{
    /// <summary>An S-57 ISO/IEC 8211 dataset.</summary>
    S57,

    /// <summary>An S-101 ISO/IEC 8211 dataset represented in the S-128 catalogue.</summary>
    S101,

    /// <summary>An S-102 HDF5 bathymetric surface dataset.</summary>
    S102,

    /// <summary>An S-122 GML marine protected area dataset.</summary>
    S122
}

/// <summary>
/// Identifies an export encoding engine. Tracks using different engines have independent versions and lifecycles.
/// </summary>
public enum ExportEngineKind
{
    /// <summary>ISO/IEC 8211 encoding used by S-57 and S-101.</summary>
    IsoIec8211,

    /// <summary>HDF5 encoding used by S-102.</summary>
    Hdf5,

    /// <summary>GML encoding used by S-122.</summary>
    Gml
}

/// <summary>
/// Identifies durable binary or textual content associated with a product revision.
/// </summary>
public enum ProductArtifactKind
{
    /// <summary>The complete source YAML used to build a candidate.</summary>
    DatasetYaml,

    /// <summary>The accumulated YAML description of detected source changes.</summary>
    ChangeSummaryYaml,

    /// <summary>A complete exchange set produced by an export engine.</summary>
    ExchangeSet,

    /// <summary>An ISO/IEC 8211 compiler index.</summary>
    CompilerIndex,

    /// <summary>A catalogue signature.</summary>
    CatalogueSignature,

    /// <summary>A validation result or report.</summary>
    ValidationReport,

    /// <summary>A validator-produced diagnostic file such as a SevenCs VLD log or shapefile bundle.</summary>
    ValidationDiagnostic,

    /// <summary>An original IC-ENC response attachment from a real or simulated delivery.</summary>
    IcEncReport
}

