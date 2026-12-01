using S100FC.ProductCatalogue;
using S100FC.ProductCatalogue.Archive;
using S100FC.YAML;
using S100FC;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Checks the archive reader's edit and feature identity rules.</summary>
public sealed class ArchiveObservationTests
{
    [Fact]
    public void EmptyExtensionUidUsesArchivedGlobalIdOrStopsSafely() {
        var globalId = Guid.NewGuid();

        Assert.Equal(globalId.ToString("B"), ProductManagerGDB.ResolveFeatureId(Guid.Empty.ToString("B"), globalId));
        Assert.Throws<InvalidOperationException>(() => ProductManagerGDB.ResolveFeatureId(Guid.Empty.ToString("B"), Guid.Empty));
    }

    [Fact]
    public void SummaryContainsOnlyTheEditedDepthContourValueAndDeduplicatesPaths() {
        var row = new ArchiveRow {
            Code = "DepthContour", BeforeCode = "DepthContour",
            BeforeAttributeBindings = "{\"valueOfDepthContour\":10,\"quality\":{\"category\":1}}",
            AttributeBindings = "{\"quality\":{\"category\":1},\"valueOfDepthContour\":67}",
            BeforeFeatureBindings = "[{\"featureId\":\"a\",\"role\":\"same\"}]",
            FeatureBindings = "[{\"role\":\"same\",\"featureId\":\"a\"}]",
            BeforeInformationBindings = "[]", InformationBindings = "[]"
        };
        Assert.Equal(["attributes.valueOfDepthContour"], EncArchiveChanges.GetObservedAttributePaths(row));
    }

    [Fact]
    public void AddedRemovedNestedValuesBindingsAndDeletionAreDistinguished() {
        var row = new ArchiveRow {
            Code = "DepthContour", BeforeCode = "DepthContour",
            BeforeAttributeBindings = "{\"nested\":{\"old\":null},\"items\":[1,2]}",
            AttributeBindings = "{\"nested\":{\"new\":null},\"items\":[1,3]}",
            BeforeFeatureBindings = "[]", FeatureBindings = "[{\"featureId\":\"a\"}]"
        };
        Assert.Equal(new[] { "attributes.items[1]", "attributes.nested.new", "attributes.nested.old", "featureBindings" }, EncArchiveChanges.GetObservedAttributePaths(row));
        row.Deleted = true;
        Assert.Equal(["$deleted"], EncArchiveChanges.GetObservedAttributePaths(row));
    }

    [Fact]
    public void RepeatedEditsUseTheFirstAndFinalStatesOnly() {
        // The archive composer supplies the state at the watermark and the newest state.
        var row = new ArchiveRow {
            Code = "DepthContour", BeforeCode = "DepthContour",
            BeforeAttributeBindings = "{\"valueOfDepthContour\":10}",
            AttributeBindings = "{\"valueOfDepthContour\":10}",
            BeforeFeatureBindings = "[]", FeatureBindings = "[]"
        };
        Assert.Empty(EncArchiveChanges.GetObservedAttributePaths(row));
        row.AttributeBindings = "{\"valueOfDepthContour\":67}";
        Assert.Equal(["attributes.valueOfDepthContour"], EncArchiveChanges.GetObservedAttributePaths(row));
    }
}
