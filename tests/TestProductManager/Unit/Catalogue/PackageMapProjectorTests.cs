using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.PackageManagement;

namespace TestProductCatalogueAPI.Unit.Catalogue;

public sealed class PackageMapProjectorTests
{
    [Fact]
    public void ReusesAggregateAndMemberStateWithoutCandidateHistory() {
        var package = CreatePackage();
        package.Held = true;
        package.Pending = DateTimeOffset.UtcNow;
        var peer = new ProductSnapshot {
            ProductId = Guid.NewGuid(), PackageId = package.PackageId, DatasetName = "PEER", ProductSpecification = "S-57",
            PublishedEdition = 7, PublishedUpdate = 1
        };
        package.Products.Add(peer);
        var map = Assert.Single(PackageMapProjector.Project([package], [
            Primary(), new(new("PRIMARY", "PEER", "S-57", 7, 1), null, 3, 90000)
        ], "S-101"));
        Assert.Equal(package.PackageId, map.PackageId);
        Assert.True(map.Held);
        Assert.Equal(LifecycleStatus.ChangesDetected, map.Status);
        Assert.Equal(2, map.Products.Length);
        Assert.All(map.Products, product => Assert.Equal(LifecycleStatus.ChangesDetected, product.Status));
        var primary = Assert.Single(map.Products, product => product.ProductSpecification == "S-101");
        Assert.Equal("rectangle", primary.Aoi);
        Assert.Equal(90000L, primary.OptimumDisplayScale);
        Assert.Equal(4, primary.SpecificUsage);
        Assert.Equal(3, primary.PublishedEdition);
        Assert.Null(Assert.Single(map.Products, product => product.ProductId == peer.ProductId).Aoi);
    }

    [Fact]
    public void SingleProductAndSpecificationFilteringPreservePublishedIdentity() {
        var package = CreatePackage();
        var map = Assert.Single(PackageMapProjector.Project([package], [Primary()], "S-101"));
        Assert.Equal(LifecycleStatus.Idle, map.Status);
        Assert.Equal(package.Primary.ProductId, Assert.Single(map.Products).ProductId);
        Assert.Empty(PackageMapProjector.Project([package], [Primary()], "S-102"));
        Assert.Empty(PackageMapProjector.Project([package], [Primary() with { Aoi = null }], "S-101"));
    }

    [Fact]
    public void RejectsUnreconciledMembershipAndDoesNotJoinConflictingPeerMetadata() {
        var package = CreatePackage();
        package.Products.Add(new() {
            ProductId = Guid.NewGuid(), PackageId = package.PackageId, DatasetName = "OLD", ProductSpecification = "S-57"
        });
        var observation = new CatalogueMapMember[] { Primary(), new(new("PRIMARY", "NEW", "S-57", 8, 0), null, 5, 12000) };
        Assert.Throws<CatalogueUnavailableException>(() => PackageMapProjector.Project([package], observation, "S-101"));
        package.CatalogueConflict = true;
        var map = Assert.Single(PackageMapProjector.Project([package], observation, "S-101"));
        Assert.Equal(LifecycleStatus.Error, map.Status);
        Assert.True(map.CatalogueConflict);
        var old = Assert.Single(map.Products, product => product.DatasetName == "OLD");
        Assert.Null(old.SpecificUsage);
        Assert.Null(old.OptimumDisplayScale);
    }

    private static CatalogueMapMember Primary() => new(new("PRIMARY", "PRIMARY", "S-101", 3, 2), "rectangle", 4, 90000);

    private static PackageSnapshot CreatePackage() {
        var package = new PackageSnapshot { PackageId = Guid.NewGuid(), PackageName = "PRIMARY" };
        package.Products.Add(new() {
            ProductId = Guid.NewGuid(), PackageId = package.PackageId, DatasetName = "PRIMARY", ProductSpecification = "S-101",
            PublishedEdition = 3, PublishedUpdate = 2
        });
        return package;
    }
}
