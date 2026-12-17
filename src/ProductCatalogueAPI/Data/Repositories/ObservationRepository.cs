using System.Text.Json;
using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Stores detector checkpoints, pending observations and shared ENC sources.</summary>
internal sealed class ObservationRepository(SqlSession db)
{
    internal Task<DateTimeOffset?> Checkpoint(string key) =>
        db.Find<DateTimeOffset?>("SELECT through_utc FROM dbo.JobRunState WHERE job_name=@key", new { key });

    internal Task<int> Advance(string key, DateTimeOffset through) => db.Exec("""
        UPDATE dbo.JobRunState SET through_utc=@through WHERE job_name=@key;
        IF @@ROWCOUNT=0 INSERT dbo.JobRunState(job_name,through_utc) VALUES(@key,@through);
        """, new { key, through });
    internal Task ClearThrough(Guid id, DateTimeOffset through) =>
        db.Exec("DELETE dbo.PendingObservation WHERE package_id=@id AND through_utc<=@through", new { id, through });

    internal Task SetReplay(Guid packageId, DateTimeOffset? through) =>
        db.Exec("UPDATE dbo.Package SET replay_from_utc=@through WHERE package_id=@packageId", new { through, packageId });

    /// <summary>Retain pending source evidence and the earliest source boundary until production is closed.</summary>
    internal Task Append(Guid packageId, DateTimeOffset through, EncSourceChange? change) =>
        db.Exec("""
            INSERT dbo.PendingObservation(package_id,through_utc,changes) VALUES(@packageId,@through,@payload);
            UPDATE dbo.Package SET replay_from_utc=COALESCE(replay_from_utc,@after),export_failed=0 WHERE package_id=@packageId;
            """, new { packageId, through, payload = change == null ? null : JsonSerializer.Serialize(change), after = (DateTimeOffset?)change?.AfterUtc });

    /// <summary>Advance only an eligible ENC scan. The admitted production cutoff is independent.</summary>
    internal Task InspectEnc(Guid packageId, DateTimeOffset through, bool clearLiveReplay = false) =>
        db.Exec("""
            UPDATE dbo.Package SET scan_through_utc=@through,
                live_replay_from_utc=CASE WHEN @clearLiveReplay=1 THEN NULL ELSE live_replay_from_utc END
            WHERE package_id=@packageId AND (scan_through_utc IS NULL OR scan_through_utc<=@through)
            """, new { packageId, through, clearLiveReplay });

    /// <summary>Replace an unadmitted net observation atomically; the scan window stays open until relevance is decided.</summary>
    internal async Task ReplaceEncObservation(Guid packageId, DateTimeOffset through, EncSourceChange change) {
        await ClearThrough(packageId, through);
        await Append(packageId, through, change);
    }

    /// <summary>Admit both candidates against the same immutable observation cutoff.</summary>
    internal async Task AdmitEnc(Guid packageId, DateTimeOffset through, DateTimeOffset lower) {
        WorkflowConflict.Require(await db.Exec("""
            UPDATE dbo.Package SET source_through_utc=@through,
                scan_through_utc=CASE WHEN scan_through_utc>@through THEN scan_through_utc ELSE @through END,
                replay_from_utc=COALESCE(replay_from_utc,@lower)
            WHERE package_id=@packageId AND (source_through_utc IS NULL OR source_through_utc<=@through)
            """, new { packageId, through, lower }) == 1);
    }

    /// <summary>Retain unpublished source history for Live mode without rewinding Simulation's scan cursor.</summary>
    internal Task CompleteEncSimulation(Guid packageId) =>
        db.Exec("""
            UPDATE dbo.Package SET live_replay_from_utc=CASE
                WHEN live_replay_from_utc IS NULL OR replay_from_utc<live_replay_from_utc THEN replay_from_utc
                ELSE live_replay_from_utc END, replay_from_utc=NULL
            WHERE package_id=@packageId
            """, new { packageId });

    /// <summary>Close rejection without changing the last admitted source cutoff or published versions.</summary>
    internal Task CloseEncRejection(Guid packageId) =>
        db.Exec("""
            DELETE dbo.PendingObservation WHERE package_id=@packageId;
            UPDATE dbo.Package SET export_failed=0, replay_from_utc=NULL,live_replay_from_utc=NULL
            WHERE package_id=@packageId
            """, new { packageId });

    /// <summary>Find the previous shared snapshot even after its candidates have been closed.</summary>
    internal Task<Guid?> LatestSnapshot(Guid packageId) =>
        db.Find<Guid?>("SELECT TOP(1) snapshot_id FROM dbo.EncSnapshot WHERE package_id=@packageId ORDER BY admission_order DESC", new { packageId });

    internal Task ReplaySurface(Guid packageId, DateTimeOffset replay) =>
        db.Exec("""
            INSERT dbo.PendingObservation(package_id,through_utc) VALUES(@packageId,@replay);
            UPDATE dbo.Package SET replay_from_utc=NULL WHERE package_id=@packageId;
            """, new { packageId, replay });

    internal async Task<EncSourceChange[]> Changes(Guid id, DateTimeOffset through) {
        var rows = await db.Rows<string>("SELECT changes FROM dbo.PendingObservation WHERE package_id=@id AND through_utc<=@through AND changes IS NOT NULL ORDER BY through_utc",
            new { id, through });
        return rows.Select(s => JsonSerializer.Deserialize<EncSourceChange>(s) ?? throw new WorkflowConflict()).ToArray();
    }

    internal sealed record Source(string DatasetYaml, string SummaryYaml);
    internal Task<Source> SourceFor(Guid snapshot) =>
        db.One<Source>("SELECT dataset_yaml,summary_yaml FROM dbo.EncSnapshot WHERE snapshot_id=@snapshot", new { snapshot });

    internal Task<string> Yaml(Guid? snapshot) =>
        db.One<string>("SELECT dataset_yaml FROM dbo.EncSnapshot WHERE snapshot_id=@snapshot", new { snapshot });

    internal Task SaveSnapshot(Guid id, Guid packageId, DateTimeOffset through, string yaml, string summary, Guid primary, Guid peer) =>
        db.Exec("""
            INSERT dbo.EncSnapshot(snapshot_id,package_id,source_through_utc,dataset_yaml,summary_yaml,s101_product_id,s57_product_id)
            VALUES(@id,@packageId,@through,@yaml,@summary,@primary,@peer)
            """, new { id, packageId, through, yaml, summary, primary, peer });
}
