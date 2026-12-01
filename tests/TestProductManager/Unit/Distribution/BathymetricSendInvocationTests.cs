using System.Text.Json;
using Hangfire.Server;
using Hangfire.Storage;
using ProductCatalogueAPI.Jobs;
using ProductCatalogueAPI.Options;

namespace TestProductCatalogueAPI.Unit.Distribution;

/// <summary>Verifies both stored CLR signatures can be deserialized into the actual retained Hangfire send job.</summary>
public sealed class BathymetricSendInvocationTests
{
    /// <summary>Checks persisted job arguments and target method resolution independently of any provider or SQL store.</summary>
    [Theory]
    [InlineData("ProductCatalogueAPI.Options.SendToIcEncMode, ProductCatalogueAPI", typeof(SendToIcEncMode))]
    [InlineData("ProductCatalogue.Contracts.SendToIcEncMode, ProductCatalogue.Contracts", typeof(ProductCatalogue.Contracts.SendToIcEncMode))]
    public void StoredInvocationResolves(string serializedModeType, Type modeType) {
        var id = Guid.NewGuid();
        var parameterTypes = JsonSerializer.Serialize(new[] {
            typeof(string).AssemblyQualifiedName, typeof(Guid).AssemblyQualifiedName, serializedModeType,
            typeof(CancellationToken).AssemblyQualifiedName, typeof(PerformContext).AssemblyQualifiedName
        });
        var arguments = JsonSerializer.Serialize(new[] { "\"102DK123\"", JsonSerializer.Serialize(id), "2", "null", "null" });
        var invocation = new InvocationData("ProductCatalogueAPI.Jobs.SendBathymetricSurfaceJob, ProductCatalogueAPI",
            "RunAsync", parameterTypes, arguments);

        var job = invocation.DeserializeJob();

        Assert.Equal(typeof(SendBathymetricSurfaceJob), job.Type);
        Assert.Equal(modeType, job.Method.GetParameters()[2].ParameterType);
        Assert.Equal("102DK123", job.Args[0]);
        Assert.Equal(id, job.Args[1]);
        Assert.Equal(2, Convert.ToInt32(job.Args[2]));
    }
}
