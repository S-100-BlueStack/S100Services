using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Records;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Services.Operations;

namespace TestProductCatalogueAPI.Unit.Api;

/// <summary>Checks paired status precedence and the action response's use of the shared resolver.</summary>
public sealed class EncPackageAggregateResponseTests
{
    /// <summary>The result is independent of member order and cannot report a successful pair from one successful member.</summary>
    [Theory]
    [InlineData(ProductState.ReadyForDistribution, ProductState.ReadyForDistribution, EncPackageStatus.Ready)]
    [InlineData(ProductState.AcceptedForDistribution, ProductState.AcceptedForDistribution, EncPackageStatus.AcceptedForDistribution)]
    [InlineData(ProductState.Published, ProductState.Published, EncPackageStatus.Idle)]
    [InlineData(ProductState.Error, ProductState.ReadyForDistribution, EncPackageStatus.Error)]
    [InlineData(ProductState.Error, ProductState.InTransit, EncPackageStatus.Error)]
    [InlineData(ProductState.Rejected, ProductState.AcceptedForDistribution, EncPackageStatus.Error)]
    [InlineData(ProductState.Frozen, ProductState.Error, EncPackageStatus.Error)]
    [InlineData(ProductState.Frozen, ProductState.InTransit, EncPackageStatus.Hold)]
    [InlineData(ProductState.Exporting, ProductState.ReadyForDistribution, EncPackageStatus.Exporting)]
    [InlineData(ProductState.Validating, ProductState.ReadyForDistribution, EncPackageStatus.Validating)]
    [InlineData(ProductState.InTransit, ProductState.ReadyForDistribution, EncPackageStatus.InTransit)]
    [InlineData(ProductState.InTransit, ProductState.AcceptedForDistribution, EncPackageStatus.InTransit)]
    [InlineData(ProductState.AcceptedForDistribution, ProductState.ReadyForDistribution, EncPackageStatus.InTransit)]
    [InlineData(ProductState.Published, ProductState.AcceptedForDistribution, EncPackageStatus.InTransit)]
    [InlineData(ProductState.Idle, ProductState.ReadyForDistribution, EncPackageStatus.Error)]
    [InlineData(ProductState.Cancelled, ProductState.ReadyForDistribution, EncPackageStatus.Error)]
    public void MemberStatesHaveSymmetricPrecedence(ProductState first, ProductState second, EncPackageStatus expected) {
        var package = new EncPackage();
        Assert.Equal(expected, EncPackageStatusResolver.Resolve(package, new() { State = first }, new() { State = second }));
        Assert.Equal(expected, EncPackageStatusResolver.Resolve(package, new() { State = second }, new() { State = first }));
    }

    /// <summary>A discarded or absent export cannot count toward paired success.</summary>
    [Fact]
    public void BothMembersAreRequiredForSuccess() {
        var ready = new ProductExportTrackRecord { State = ProductState.ReadyForDistribution };
        Assert.Equal(EncPackageStatus.Error, EncPackageStatusResolver.Resolve(new(), null, ready));
        Assert.Equal(EncPackageStatus.Error, EncPackageStatusResolver.Resolve(new() { S57Discarded = true }, ready, ready));
        Assert.Equal(EncPackageStatus.Error, EncPackageStatusResolver.Resolve(null, ready, ready));
        Assert.NotNull(EncPackageStatusResolver.GetErrorMessage(new() { S57Discarded = true }, ready, ready));
    }

    /// <summary>An active snapshot without candidate work is inconsistent, even if both tracks are idle.</summary>
    [Fact]
    public void ActivePackageWithoutCandidatesIsErrorButAbsentPackageIsIdle() {
        var idle = new ProductExportTrackRecord { State = ProductState.Idle };
        Assert.Equal(EncPackageStatus.Error, EncPackageStatusResolver.Resolve(new(), idle, idle));
        Assert.Equal(EncPackageStatus.Idle, EncPackageStatusResolver.Resolve(null, idle, idle));
        Assert.Equal(EncPackageStatus.Error, EncPackageStatusResolver.Resolve(new(), null, new() { State = ProductState.Frozen }));
    }

    /// <summary>Every possible failure combination wins over a successful, held, or processing counterpart.</summary>
}
