using ProductCatalogueAPI.Data.Models;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Proves the retained live ENC path can reconcile orphaned transmissions without reopening old jobs.</summary>
public sealed class OrphanedEncDeliverySqlTests
{
    /// <summary>Reconciliation requires the exact unconfirmed revision and permanently consumes the old live invocation.</summary>
    [DpcSqlTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolveExactOrphanedLiveDelivery(bool received) {
        await using var db = await DpcSqlDatabase.CreateAsync(freshSchema: true);
        const string name = "101DK005ESBJG";
        const string job = "prior-live-job";
        var now = DateTime.UtcNow;
        var track = await db.Workflows.GetOrCreateTrackAsync(name, ProductSpecification.S101, ExportEngineKind.IsoIec8211, 0, 0);
        await db.Workflows.BeginExportAsync(track.Id, 1, 0, "test", now);
        var revision = await db.Workflows.AddRevisionAsync(new(track.Id, ExportRevisionType.NewEdition, 1, 0, "versioned source", null, "test", now));
        await db.Workflows.SetStateAsync(track.Id, ProductState.InTransit, "test", now);
        var delivery = Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT dbo.ProductIcEncDelivery(delivery_id, product_export_track_id, product_revision_id, job_id, status, reserved_at_utc, is_simulation)
            VALUES(@Delivery, @Track, @Revision, @Job, 'Sending', SYSUTCDATETIME(), 0);
            """, new { Delivery = delivery, Track = track.Id, Revision = revision, Job = job });
        var repository = db.CreateDeliveryRepository();

        Assert.False(await repository.ReconcileOrphanedEncAsync(delivery, Guid.NewGuid(), job, received, "INTAKE-123", "operator", default));
        Assert.False(await repository.ReconcileOrphanedEncAsync(delivery, revision, "unrelated-job", received, "INTAKE-123", "operator", default));
        Assert.True(await repository.ReconcileOrphanedEncAsync(delivery, revision, job, received, "INTAKE-123", "operator", default));
        Assert.Null(await repository.ReserveAsync(name, ProductSpecification.S101, 1, 0, job, now, default));
        Assert.Equal(received ? "Delivered" : "NotDelivered", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery;"));
    }
}
