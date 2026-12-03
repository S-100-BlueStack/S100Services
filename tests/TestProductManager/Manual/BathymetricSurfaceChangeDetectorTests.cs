using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ArcGisHost = ArcGIS.Core.Hosting.Host;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.DDL;
using ArcGIS.Core.Geometry;
using System.Text.Json;


namespace TestProductCatalogueAPI.Manual;

/// <summary>Exercises the bathymetric detector and its ArcGIS inputs without starting the API or Hangfire.</summary>
/// <remarks>Use a test S-128 catalogue with bathymetric footprints and read-only credentials for the two feature services.</remarks>
public sealed class BathymetricSurfaceChangeDetectorTests
{
    private object datamanager;

    private static string SaveChangedAreas(
        Polygon addedAreas,
        Polygon deletedAreas) {
        if (addedAreas == null)
            throw new ArgumentNullException(nameof(addedAreas));

        if (deletedAreas == null)
            throw new ArgumentNullException(nameof(deletedAreas));

        var spatialReference = addedAreas.SpatialReference;

        if (spatialReference == null ||
            deletedAreas.SpatialReference == null ||
            !spatialReference.IsEqual(deletedAreas.SpatialReference)) {
            throw new ArgumentException(
                "Both polygons must have the same spatial reference.");
        }

        const string folder = @"C:\temp";
        const string featureClassName = "Changes";

        Directory.CreateDirectory(folder);

        string timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff");
        string geodatabasePath = Path.Combine(
            folder,
            $"GeometryChanges_{timestamp}_UTC.geodatabase");

        var connection = new MobileGeodatabaseConnectionPath(
            new Uri(geodatabasePath));

        using var geodatabase = SchemaBuilder.CreateGeodatabase(connection);

        var fields = new List<FieldDescription>
        {
        FieldDescription.CreateObjectIDField(),
        new FieldDescription("ChangeType", FieldType.String)
        {
            Length = 10
        }
    };

        var shapeDescription = new ShapeDescription(
            GeometryType.Polygon,
            spatialReference) {
            HasZ = addedAreas.HasZ || deletedAreas.HasZ,
            HasM = addedAreas.HasM || deletedAreas.HasM
        };

        var schemaBuilder = new SchemaBuilder(geodatabase);

        schemaBuilder.Create(new FeatureClassDescription(
            featureClassName,
            fields,
            shapeDescription));

        if (!schemaBuilder.Build()) {
            throw new InvalidOperationException(
                "Failed to create Changes feature class: " +
                string.Join("; ", schemaBuilder.ErrorMessages));
        }

        using var featureClass =
            geodatabase.OpenDataset<FeatureClass>(featureClassName);

        using var definition = featureClass.GetDefinition();
        string shapeField = definition.GetShapeField();

        geodatabase.ApplyEdits(() => {
            foreach (var change in new[]
            {
            (Geometry: addedAreas, Type: "Added"),
            (Geometry: deletedAreas, Type: "Deleted")
        }) {
                if (change.Geometry.IsEmpty)
                    continue;

                using var buffer = featureClass.CreateRowBuffer();

                buffer[shapeField] = change.Geometry;
                buffer["ChangeType"] = change.Type;

                using var feature = featureClass.CreateRow(buffer);
            }
        });

        return geodatabasePath;
    }


    /// <summary>Verifies the S-128 catalogue contains bathymetric polygons and both feature services can be read.</summary>
    /// <returns>A task that completes when all three inputs are available.</returns>
    [Fact]
    public async Task ReadBathymetricInputs() {
        if (!System.Diagnostics.Debugger.IsAttached)
            return;

        var lastRun = new DateTime(2026, 12, 1, 15, 20, 0, DateTimeKind.Local);

        using var dataManager = new BathyDataManager();
        
        await dataManager.RunOnStaAsync(() => ArcGisHost.Initialize(ArcGisHost.LicenseProductCode.ArcGISPro), CancellationToken.None);

        var updatedProducts = await dataManager.UpdatedProductsSince(lastRun, CancellationToken.None);




    }

    /// <summary>Calls the real detector directly with a one-hour UTC scan window and an offline ProductCatalogue client.</summary>
    /// <returns>A task that completes when the detector completes its scan.</returns>
    [Fact]
    public async Task RunDetectorDirectly() {
        if (!System.Diagnostics.Debugger.IsAttached)
            return;

        using var dataManager = new BathyDataManager();
        using var http = new HttpClient(new OfflineApiHandler()) { BaseAddress = new Uri("https://productcatalogue.invalid/") };
        var detector = new BathymetricSurfaceChangeDetector(dataManager, new BathymetricSurfaceClient(http));

        var scanThroughUtc = DateTime.UtcNow;
        await detector.DetectAsync(scanThroughUtc.AddHours(-1), scanThroughUtc, CancellationToken.None);
    }


    /// <summary>Stops the manual run at the first ProductCatalogue API call.</summary>
    private sealed class OfflineApiHandler : HttpMessageHandler
    {
        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The manual bathymetric detector test blocks ProductCatalogue API calls.");
    }
}


