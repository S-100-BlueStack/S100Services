using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogue.Scheduler.Execution.ENC;

namespace TestProductCatalogueAPI.Unit.Export;

/// <summary>Verifies that local artifacts survive an unconfirmed or failed job outcome.</summary>
public sealed class EncMemberWorkspaceTests
{
    /// <summary>Only a confirmed successful receipt permits the attempt workspace to be deleted.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinalizationRetainsFailedWorkspace(bool completed) {
        var root = EncMemberWorkspace.GetWorkspacePath(Guid.NewGuid());
        Directory.CreateDirectory(root);
        try {
            var yaml = Path.Combine(root, "source.yaml");
            File.WriteAllText(yaml, "fixture");
            EncMemberWorkspace.FinalizeWorkspace(root, completed, NullLogger.Instance, Guid.NewGuid());
            Assert.Equal(!completed, File.Exists(yaml));
            Assert.Equal(!completed, Directory.Exists(root));
        }
        finally {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
