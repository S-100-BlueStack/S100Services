using ProductCatalogueAPI.Data.Models;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises version fences and orphaned live delivery recovery using the actual System repository.</summary>
public sealed class BathymetricRecoverySqlTests
{
    private const string Cell = "102DK123";

    /// <summary>Both recovery outcomes require the exact handoff, and an old invocation cannot resend after confirmed absence.</summary>
    [DpcSqlTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconcileOrphanedExactAttempt(bool received) {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        var exports = db.CreateExternalExports();
        var exportId = Guid.NewGuid();
        var reserved = Assert.Single((await exports.StartAsync([(Cell, 3, 1)], exportId, ProductSpecification.S102,
            ExportEngineKind.Hdf5, "producer", default))!);
        var bytes = "test exchange set"u8.ToArray();
        Assert.Null(await exports.CompleteAsync(Cell, ProductSpecification.S102, exportId, 3, 2, true,
            reserved.Edition, bytes, null, "producer", default));
        Assert.Null(await exports.CompleteAsync(Cell, ProductSpecification.S102, exportId, 4, 0, true,
            reserved.Edition, bytes, null, "producer", default));
        Assert.NotNull(await exports.CompleteAsync(Cell, ProductSpecification.S102, exportId, 3, 1, true,
            reserved.Edition, bytes, null, "producer", default));

        Assert.Null(await exports.ReserveDeliveryAsync(Cell, ProductSpecification.S102, exportId, 4, 0, "job", false, default));
        var sent = await exports.ReserveDeliveryAsync(Cell, ProductSpecification.S102, exportId, 3, 1, "job", false, default);
        Assert.NotNull(sent);
        Assert.False(await exports.ReconcileOrphanedAsync(Cell, ProductSpecification.S102, exportId, sent!.Id,
            "other-job", received, "INTAKE-123", "operator", default));
        Assert.Null(await exports.ReserveDeliveryAsync(Cell, ProductSpecification.S102, exportId, 3, 1, "other-job", false, default));
        Assert.True(await exports.ReconcileOrphanedAsync(Cell, ProductSpecification.S102, exportId, sent.Id,
            "job", received, "INTAKE-123", "operator", default));
        Assert.Null(await exports.ReserveDeliveryAsync(Cell, ProductSpecification.S102, exportId, 3, 1, "job", false, default));

        var status = Assert.Single(await exports.GetCurrentAsync(Cell, ProductSpecification.S102, default));
        Assert.Equal(received ? ExternalProductExportStatus.Submitted : ExternalProductExportStatus.ReadyForDistribution, status.Status);
        Assert.Equal(received ? "Delivered" : "NotDelivered", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery;"));
    }
}
