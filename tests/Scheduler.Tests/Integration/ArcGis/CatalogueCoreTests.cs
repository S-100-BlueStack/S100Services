using System.Diagnostics;
using System.Reflection;
using ArcGIS.Core.Data;
using S100FC;
using S100FC.ProductCatalogue;
using S100FC.S128.FeatureTypes;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Checks native-facing catalogue filters and STA dispatch in the Scheduler's Core.</summary>
public sealed class CatalogueCoreTests
{
    [Fact]
    public void DatasetAoiQueryFilterRestrictsRowsAndHydratedFields() {
        var method = typeof(ProductManagerGDB).GetMethod(
            "CreateDatasetAoiQueryFilter",
            BindingFlags.NonPublic | BindingFlags.Static
        );
        Assert.NotNull(method);

        var filter = Assert.IsType<QueryFilter>(method.Invoke(null, null));

        Assert.Equal(
            "upper(ps) = 'S-128' AND code = 'ElectronicProduct'",
            filter.WhereClause
        );
        Assert.Equal("attributebindings, shape", filter.SubFields);
    }

    [Theory]
    [InlineData("S-101", "S101", true)]
    [InlineData("S-57", "S57", true)]
    [InlineData("S-57", "S101", false)]
    [InlineData("S-128", "S101", false)]
    public void DatasetAoiUsesTheSpecificationOfTheUnflattenedProduct(string actualProductSpecification, string requestedProductSpecification, bool expectedMatch) {
        var attrBindings = new ElectronicProduct {
            datasetName = "TEST",
            optimumDisplayScale = 90_000,
            specificUsage = 3,
            productSpecification = new S100FC.S128.ComplexAttributes.productSpecification {
                name = actualProductSpecification
            }
        }.Flatten();
        var method = typeof(ProductManagerGDB).GetMethod("MatchesProductSpecification", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var product = AttributeFlattenExtensions.UnflattenFeatureType<ElectronicProduct>(attrBindings);
        var matches = Assert.IsType<bool>(method.Invoke(null, [product, requestedProductSpecification]));

        Assert.Equal(expectedMatch, matches);
    }

    [Theory]
    [InlineData("deleted-feature", true)]
    [InlineData("current-feature", false)]
    [InlineData("CURRENT-FEATURE", false)]
    public void ArchivedFeatureIsDeletedOnlyWhenItsUidIsAbsentFromTheCurrentFeatureClass(string featureId, bool expectedDeleted) {
        var currentFeatureIds = new HashSet<string>(["current-feature"], StringComparer.OrdinalIgnoreCase);

        Assert.Equal(expectedDeleted, ProductManagerGDB.IsDeletedFeature(featureId, currentFeatureIds));
    }

    [Fact]
    public async Task SingleThreadTaskSchedulerPreservesActivityCorrelation() {
        using var scheduler = new SingleThreadTaskScheduler();
        var taskFactory = new TaskFactory(scheduler);
        using var activity = new Activity("BE-103 scheduler correlation test")
            .SetIdFormat(ActivityIdFormat.W3C)
            .Start();
        var expectedCorrelationId = activity.TraceId.ToString();

        var observedCorrelationId = await taskFactory.StartNew(
            () => Activity.Current?.TraceId.ToString()
        );

        Assert.Equal(expectedCorrelationId, observedCorrelationId);
    }

    [Fact]
    public async Task SingleThreadTaskSchedulerUsesStaForArcGisOwnership() {
        using var scheduler = new SingleThreadTaskScheduler();
        var taskFactory = new TaskFactory(scheduler);

        var apartmentState = await taskFactory.StartNew(
            () => Thread.CurrentThread.GetApartmentState()
        );

        Assert.Equal(ApartmentState.STA, apartmentState);
    }
}
