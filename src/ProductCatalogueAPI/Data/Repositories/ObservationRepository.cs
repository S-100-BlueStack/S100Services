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

    /// <summary>Retain the earliest required replay boundary while a package is busy or held.</summary>
    internal Task Append(Guid packageId, DateTimeOffset through, EncSourceChange? change) =>
        db.Exec("""
            INSERT dbo.PendingObservation(package_id,through_utc,changes) VALUES(@packageId,@through,@payload);
            UPDATE dbo.Package SET replay_from_utc=COALESCE(replay_from_utc,@after),export_failed=0 WHERE package_id=@packageId;
            """, new { packageId, through, payload = change == null ? null : JsonSerializer.Serialize(change), after = (DateTimeOffset?)change?.AfterUtc });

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

    internal Task SaveSnapshot(Guid id, Guid packageId, DateTimeOffset through, string yaml, string summary, Guid primary, Guid? peer) =>
        db.Exec("""
            INSERT dbo.EncSnapshot(snapshot_id,package_id,source_through_utc,dataset_yaml,summary_yaml,s101_product_id,s57_product_id)
            VALUES(@id,@packageId,@through,@yaml,@summary,@primary,@peer)
            """, new { id, packageId, through, yaml, summary, primary, peer });
}
