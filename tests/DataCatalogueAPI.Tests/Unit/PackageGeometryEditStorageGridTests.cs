using DataCatalague.Api.Repositories;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageGeometryEditStorageGridTests
{
    [Fact]
    public void Non_grid_point_accepts_only_the_expected_node() {
        var grid = new GeometryStorageGrid(-400d, 10_000_000d);
        const double prepared = 12.341278934;
        var expected = grid.Origin + 4_123_412_789d / grid.Scale;
        var neighboring = grid.Origin + 4_123_412_790d / grid.Scale;
        Assert.True(grid.IsExpectedNode(prepared, expected));
        Assert.False(grid.IsExpectedNode(prepared, neighboring));
        Assert.False(grid.IsExpectedNode(prepared, prepared));
        Assert.True(grid.IsExpectedNode(neighboring, neighboring));
    }

    [Fact]
    public void Neutral_z_accepts_its_canonical_nonzero_node_and_rejects_even_subcell_legacy_values() {
        var grid = new GeometryStorageGrid(-0.10003d, 10_000d);
        var zeroNode = grid.Origin + 1000d / grid.Scale;
        Assert.NotEqual(0d, zeroNode);
        Assert.True(grid.IsExpectedNode(0d, zeroNode));
        Assert.False(grid.IsExpectedNode(0d, 0.00001d));
        Assert.False(grid.IsExpectedNode(0d, 5d));
    }

    [Fact]
    public void Ambiguous_or_unresolvable_grids_do_not_validate_changed_ordinates() {
        Assert.False(new GeometryStorageGrid(0d, 4d).IsExpectedNode(0.125d, 0d));
        Assert.False(new GeometryStorageGrid(0d, 4d).IsExpectedNode(0.125d, 0.25d));
        Assert.False(new GeometryStorageGrid(0d, 0d).IsExpectedNode(12d, 12d));
        Assert.False(new GeometryStorageGrid(double.NaN, 10d).IsExpectedNode(12d, 12d));
        Assert.False(new GeometryStorageGrid(0d, 100d).IsExpectedNode(double.PositiveInfinity, 12d));
    }
}
