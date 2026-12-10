using S100FC.ProductCatalogue;

namespace TestProductCatalogueAPI.Unit.Detection;

/// <summary>Tests the archive compilation scale policy without opening a geodatabase.</summary>
public sealed class CompilationScaleTests
{
    /// <summary>Accepts unassigned scales and safely normalizes missing or unusable values without changing positive scales.</summary>
    [Theory]
    [InlineData(null, 0L)]
    [InlineData("", 0L)]
    [InlineData(" ", 0L)]
    [InlineData("-1", -1L)]
    [InlineData("0", 0L)]
    [InlineData("10000", 10000L)]
    [InlineData("10000.0", 10000L)]
    [InlineData("1E4", 10000L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("9223372036854775808", 0L)]
    [InlineData("-2", 0L)]
    [InlineData("2.5", 0L)]
    [InlineData("invalid", 0L)]
    public void CompilationScaleValuesAreSafeToRead(string? value, long expected) {
        Assert.Equal(expected, ProductManagerGDB.ParseCompilationScale(value));
    }
}
