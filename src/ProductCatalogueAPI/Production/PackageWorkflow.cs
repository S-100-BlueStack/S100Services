using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Detection;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.Production.WorkflowConflict;

namespace ProductCatalogueAPI.Production;

public sealed partial class PackageWorkflow
{
    internal Task<Package[]> Packages(string? name, CancellationToken token) => store.Run(token, async sql =>
        (await sql.Packages(name)).Select(p => p.Project(Mode(p))).ToArray(), true);

    internal Task<Product?> Product(string name, CancellationToken token) => store.Run(token, async sql =>
        await sql.PackageFor(name) is Guid id && await sql.Load(id) is { } p
            ? p.Project(Mode(p)).Products.Single(x => x.DatasetName.Equals(name, StringComparison.OrdinalIgnoreCase)) : null, true);

    internal Task<ProductHistory?> History(string name, CancellationToken token) => store.Run(token, async sql =>
        await sql.Find<Guid?>("SELECT product_id FROM dbo.Product WHERE dataset_name=@name", new { name }) is Guid id ? await sql.History(id) : null, true);

    /// <summary>Recompute eligibility and profile inside the mutation transaction. No stale request may select a successor.</summary>
    internal async Task<Guid?> Command(string name, PackageAction command, string snapshot, string actor, CancellationToken token,
        DeliveryNotice? notice = null, bool manual = false) {
        IReadOnlyList<CatalogueMember>? fresh = null;
        if (command is PackageAction.Hold or PackageAction.Publish) fresh = await catalogue.ObserveAsync(token);
        return await store.Run<Guid?>(token, async sql => {
            var p = await sql.LoadOne(name);
            var mode = Mode(p);
            var view = p.Project(mode);
            Require(view.ActionSnapshot == snapshot);
            if (fresh != null) Require(Membership.Matches(p, fresh));
            if (manual) Require(environment.IsDevelopment() && command == PackageAction.Export && !p.Held && !p.CatalogueConflict &&
                p.Jobs.Count == 0 && !p.Pending.HasValue && p.Products.All(x => x.Current == null && !x.Repair));
            else Require(view.AvailableActions.Contains(command));
            Guid? job = null;
            switch (command) {
                case PackageAction.Hold:
                case PackageAction.Release:
                    await sql.Exec("UPDATE dbo.Package SET held=@held WHERE package_id=@PackageId", new { p.PackageId, held = command == PackageAction.Hold });
                    break;
                case PackageAction.Discard:
                    await sql.Record(p.PackageId, "Discard", actor);
                    foreach (var member in p.Products) await sql.Retire(member, CandidateOutcome.Discarded);
                    await sql.Exec("UPDATE dbo.Package SET export_failed=0,replay_from_utc=NULL WHERE package_id=@PackageId", new { p.PackageId });
                    break;
                case PackageAction.Acknowledge:
                    job = await Acknowledge(sql, p, notice, actor);
                    break;
                case PackageAction.CatalogueDataset:
                    job = await Register(sql, p);
                    break;
                default:
                    Require(Membership.Matches(p, catalogue.Members));
                    job = command switch {
                        PackageAction.Export => await Export(sql, p, manual),
                        PackageAction.Validate => await Validate(sql, p, p.Products.Single(x => x.RetryValidation)),
                        PackageAction.Publish => await Publish(sql, p, mode),
                        _ => throw new WorkflowConflict()
                    };
                    break;
            }
            await sql.Record(p.PackageId, manual ? "DevelopmentExport" : command.ToString(), actor);
            return job;
        });
    }

    /// <summary>Freeze detector windows at enqueue. Only the matching successful receipt moves the checkpoint.</summary>
    internal Task<Guid> Detect(EnqueueRecurringJob request, CancellationToken token) => store.Run(token, async sql => {
        var type = request.JobType;
        Require(type is DetectENCChanges or DetectBathymetricSurfaceChanges && request.RequestId != Guid.Empty);
        if (await sql.Find<Guid?>("SELECT job_id FROM dbo.Job WHERE operation_id=@RequestId AND job_type=@JobType", request) is Guid prior)
            return prior;
        Require(await sql.Find<Guid?>("SELECT job_id FROM dbo.Job WHERE job_type=@type AND finished_at_utc IS NULL", new { type }) == null);
        var through = await sql.Now();
        var last = await Checkpoint(sql, type.ToString());
        Require(!last.HasValue || last < through);
        if (type == DetectBathymetricSurfaceChanges)
            return await Queue(sql, type, new(BathyScan: new(last, through)), operation: request.RequestId);
        var baseline = DpcArchiveBaseline.Resolve(DpcArchiveBaseline.ReadConfigured(configuration, through.UtcDateTime),
            (await Checkpoint(sql, DpcArchiveBaseline.StateKey))?.UtcDateTime);
        if (baseline.HasValue) await Advance(sql, DpcArchiveBaseline.StateKey, baseline.Value);
        var after = DpcArchiveBaseline.Clamp(last?.UtcDateTime ?? baseline ?? EncChangeSummary.GetCopenhagenDayStartUtc(through.UtcDateTime), baseline);
        var replay = (await sql.Packages()).Where(p => !p.Bathymetric && p.ReplayFromUtc.HasValue)
            .Select(p => new EncSourceWindow(p.PackageName, DpcArchiveBaseline.Clamp(p.ReplayFromUtc!.Value.UtcDateTime, baseline),
                p.Products.Min(x => x.Current?.SourceThroughUtc)?.UtcDateTime))
            .Where(w => w.AfterUtc < through.UtcDateTime).Select(w => w.SnapshotUtc <= w.AfterUtc ? w with { SnapshotUtc = null } : w).ToArray();
        return await Queue(sql, type, new(Scan: new(after, through.UtcDateTime, replay)), operation: request.RequestId);
    });

    private static Task<DateTimeOffset?> Checkpoint(Session sql, string key) =>
        sql.Find<DateTimeOffset?>("SELECT through_utc FROM dbo.JobRunState WHERE job_name=@key", new { key });

    private static Task<int> Advance(Session sql, string key, DateTimeOffset through) => sql.Exec("""
        UPDATE dbo.JobRunState SET through_utc=@through WHERE job_name=@key;
        IF @@ROWCOUNT=0 INSERT dbo.JobRunState(job_name,through_utc) VALUES(@key,@through);
        """, new { key, through });

    /// <summary>Persist every observation, including held and busy packages, before moving the detector watermark.</summary>
    private async Task Scan(Session sql, Job job, CompleteJobRequest request) {
        var enc = job.Plan.Scan;
        var through = enc == null ? job.Plan.BathyScan!.ThroughUtc : new DateTimeOffset(enc.ThroughUtc);
        var changes = new Dictionary<string, EncSourceChange?>(StringComparer.OrdinalIgnoreCase);
        if (enc != null) {
            Require(request.Changes is { Length: <= 10000 } && request.BathymetricChanges == null);
            foreach (var item in request.Changes!)
                Require(item != null && ValidSource(item, enc) && item.Changes.Length + item.SinceSnapshot.Length > 0 && changes.TryAdd(item.DatasetName, item));
        }
        else {
            Require(request.BathymetricChanges is { Length: <= 10000 } && request.Changes == null &&
                (job.Plan.BathyScan!.AfterUtc.HasValue || request.BathymetricChanges.Length == 0));
            foreach (var name in request.BathymetricChanges!) {
                Require(Membership.ValidName(name));
                changes.TryAdd(name, null);
            }
        }
        foreach (var (name, change) in changes) {
            var p = await sql.LoadOne(name);
            Require(p.Bathymetric == (enc == null));
            if (change != null) {
                var latest = change.Changes.Concat(change.SinceSnapshot).Max(x => x.EditedAtUtc);
                if (latest <= p.Products.Min(x => x.Current?.SourceThroughUtc)?.UtcDateTime) continue;
            }
            await sql.Exec("""
                INSERT dbo.PendingObservation(package_id,through_utc,changes) VALUES(@PackageId,@through,@payload);
                UPDATE dbo.Package SET replay_from_utc=COALESCE(replay_from_utc,@after),export_failed=0 WHERE package_id=@PackageId;
                """, new { p.PackageId, through, payload = change == null ? null : JsonSerializer.Serialize(change), after = (DateTimeOffset?)change?.AfterUtc });
            await sql.Record(p.PackageId, "ChangesDetected", job.WorkerSid!);
        }
        await Advance(sql, job.JobType.ToString(), through);
        foreach (var p in (await sql.Packages()).Where(p => p.Bathymetric == (enc == null) && !p.ExportFailed)) {
            if (p.Bathymetric && p.Pending == null && p.ReplayFromUtc is { } replay && Mode(p) == SendToIcEncMode.Live) {
                await sql.Exec("""
                    INSERT dbo.PendingObservation(package_id,through_utc) VALUES(@PackageId,@replay);
                    UPDATE dbo.Package SET replay_from_utc=NULL WHERE package_id=@PackageId;
                    """, new { p.PackageId, replay });
                p.Pending = replay;
            }
            if (!p.Pending.HasValue) continue;
            if (!p.Project(Mode(p)).AvailableActions.Contains(PackageAction.Export) || !Membership.Matches(p, catalogue.Members)) continue;
            if (p.Products.Any(x => x.Current?.Status == LifecycleStatus.Error && x.Current.SourceThroughUtc >= p.Pending)) continue;
            await Export(sql, p, false);
        }
    }

    private static async Task<EncFeatureChange[]> Observations(Session sql, PackageRow p, DateTimeOffset through) {
        var id = p.PackageId;
        // A replay contains cumulative changes as well as a delta. Only observations newer than
        // the retained snapshot can justify replacing a healthy candidate.
        var lower = p.Products.Min(x => x.Current?.SourceThroughUtc)?.UtcDateTime ?? p.ReplayFromUtc?.UtcDateTime;
        var baseline = (await Checkpoint(sql, DpcArchiveBaseline.StateKey))?.UtcDateTime;
        if (lower == null || baseline > lower) lower = baseline;
        var rows = await sql.Rows<string>("SELECT changes FROM dbo.PendingObservation WHERE package_id=@id AND through_utc<=@through AND changes IS NOT NULL ORDER BY through_utc",
            new { id, through });
        return rows.Select(s => JsonSerializer.Deserialize<EncSourceChange>(s)!).SelectMany(s => s.Changes.Concat(s.SinceSnapshot))
            .Where(c => !lower.HasValue || c.EditedAtUtc > lower)
            .GroupBy(c => c.FeatureId, StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(c => c.EditedAtUtc)!).ToArray();
    }

    private async Task<Guid> Export(Session sql, PackageRow p, bool manual) {
        var through = p.Pending ?? (p.Initial && !manual ? p.Baseline : null) ?? await sql.Now();
        await sql.Exec("UPDATE dbo.Package SET export_failed=0 WHERE package_id=@PackageId", new { p.PackageId });
        if (p.Bathymetric) return await Reserve(sql, p, p.Primary, null, through, manual);
        var changes = await Observations(sql, p, through);
        var plan = new EncSnapshotPlan(p.PackageName, p.Primary.NextEdition, p.Primary.PublishedEdition == 0,
            changes.Where(c => c.CurrentInProduct && !c.Deleted).Select(c => c.FeatureId).ToArray(), through.UtcDateTime) {
            PriorPublishedEdition = p.Primary.PublishedEdition > 0 && p.Primary.Current == null ? p.Primary.PublishedEdition : null,
            PriorMembershipCandidates = changes.Select(c => c.FeatureId).ToArray(),
            PriorExplicitRemovals = changes.Where(c => !c.CurrentInProduct || c.Deleted).Select(c => c.FeatureId).ToArray()
        };
        return await Queue(sql, ExportDataset, new(p.Identities, Snapshot: plan, Repair: p.NeedsRepair, Manual: manual), p.PackageId);
    }

    /// <summary>Reserve only after proving relevance. Irrelevant AOI intersections never replace an existing candidate.</summary>
    private async Task Snapshot(Session sql, PackageRow p, Job job, EncSnapshotResult result) {
        var plan = job.Plan.Snapshot!;
        Require(result.Lease == job.Lease && result.IncludedFeatures is { Length: <= 200000 } &&
            result.IncludedFeatures.All(id => Guid.TryParse(id, out _)) && !string.IsNullOrWhiteSpace(result.Yaml) &&
            EncSnapshotMembership.MatchesCell(result.Yaml, p.PackageName));
        var through = new DateTimeOffset(plan.ThroughUtc);
        var changes = await Observations(sql, p, through);
        var included = result.IncludedFeatures.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = changes.Where(c => c.Deleted || !c.CurrentInProduct || !included.Contains(c.FeatureId))
            .Select(c => c.FeatureId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prior = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (removed.Count > 0) {
            foreach (var snapshot in p.Products.Select(x => x.Current?.SnapshotId).OfType<Guid>().Distinct()) {
                var old = await sql.One<Source>("SELECT dataset_yaml,summary_yaml FROM dbo.EncSnapshot WHERE snapshot_id=@snapshot", new { snapshot });
                prior.UnionWith(EncSnapshotMembership.FindSourceMembers(old.DatasetYaml, removed));
                prior.UnionWith(EncSnapshotMembership.ReadSummaryFeatureIds(old.SummaryYaml));
            }
            if (plan.PriorPublishedEdition.HasValue) {
                Require(result.PriorPublishedMembers != null && result.PriorPublishedMembers.All(removed.Contains));
                prior.UnionWith(result.PriorPublishedMembers!);
            }
        }
        var relevant = changes.Where(c => c.CurrentInProduct && !c.Deleted && included.Contains(c.FeatureId) || prior.Contains(c.FeatureId))
            .SelectMany(c => c.Paths.Select(path => new ProductChange(c.FeatureId, c.Code, path, c.EditedAtUtc, c.Deleted))).ToArray();
        if (!job.Plan.Manual && !job.Plan.Repair && relevant.Length == 0) {
            await sql.ClearThrough(p.PackageId, through);
            if (p.Products.All(x => x.Current == null))
                await sql.Exec("UPDATE dbo.Package SET replay_from_utc=NULL WHERE package_id=@PackageId", new { p.PackageId });
            return;
        }
        var id = Guid.NewGuid();
        var summary = EncChangeSummary.SerializeManual(p.PackageName, p.ReplayFromUtc?.UtcDateTime ?? plan.ThroughUtc, plan.ThroughUtc, relevant);
        await sql.Exec("""
            INSERT dbo.EncSnapshot(snapshot_id,package_id,source_through_utc,dataset_yaml,summary_yaml,s101_product_id,s57_product_id)
            VALUES(@id,@PackageId,@through,@Yaml,@summary,@primary,@peer)
            """, new { id, p.PackageId, through, result.Yaml, summary, primary = p.Primary.ProductId, peer = p.Products.SingleOrDefault(x => x.Spec == "S57")?.ProductId });
        foreach (var product in p.Targets) await Reserve(sql, p, product, id, through, job.Plan.Manual);
        if (!job.Plan.Repair || p.Targets.Count() == p.Products.Count) await sql.ClearThrough(p.PackageId, through);
    }
    private sealed record Source(string DatasetYaml, string SummaryYaml);

    private async Task<Guid> Reserve(Session sql, PackageRow p, ProductRow product, Guid? snapshot, DateTimeOffset through, bool manual) {
        Require(!product.Protected);
        await sql.Retire(product, CandidateOutcome.Superseded);
        var candidate = Guid.NewGuid();
        var edition = product.NextEdition;
        await sql.Exec("""
            INSERT dbo.Candidate(candidate_id,product_id,package_id,snapshot_id,base_edition,base_update,edition,update_number,source_through_utc,status,repaired)
            VALUES(@candidate,@ProductId,@PackageId,@snapshot,@PublishedEdition,@PublishedUpdate,@edition,0,@through,@status,@repair);
            UPDATE dbo.Product SET current_candidate_id=@candidate,repair=0 WHERE product_id=@ProductId;
            """, new {
            candidate,
            product.ProductId,
            p.PackageId,
            snapshot,
            product.PublishedEdition,
            product.PublishedUpdate,
            edition,
            through,
            status = LifecycleStatus.Exporting,
            repair = p.NeedsRepair
        });
        if (p.Bathymetric) {
            await sql.ClearThrough(p.PackageId, through);
            return await Queue(sql, ExportBathymetricSurface, new(Producer: new(candidate, product.DatasetName, product.PublishedEdition, edition, through), Manual: manual), p.PackageId, candidate);
        }
        var member = new EncMemberPlan(p.PackageId, p.PackageName, product.DatasetName, product.Spec, candidate, product.PublishedEdition,
            product.PublishedUpdate, edition, 0, snapshot!.Value, through, null);
        return await Queue(sql, ExportDataset, new(Member: member), p.PackageId, candidate);
    }

    private async Task<Guid> Validate(Session sql, PackageRow p, ProductRow product) {
        var c = product.Current!;
        Require(product.Spec == "S101" && product.ExchangeId != null && c.ValidationPassed == null);
        var member = new EncMemberPlan(p.PackageId, p.PackageName, product.DatasetName, product.Spec, c.CandidateId, c.BaseEdition, c.BaseUpdate,
            c.Edition, c.Update, c.SnapshotId!.Value, c.SourceThroughUtc, product.ExchangeId);
        await sql.Exec("UPDATE dbo.Candidate SET status=@status WHERE candidate_id=@CandidateId", new { c.CandidateId, status = LifecycleStatus.Exported });
        return await Queue(sql, ValidateDataset, new(Member: member), p.PackageId, c.CandidateId);
    }
    private static bool ValidSource(EncSourceChange source, EncScanPlan plan) {
        var replay = plan.Replay.SingleOrDefault(r => string.Equals(r.DatasetName, source.DatasetName, StringComparison.OrdinalIgnoreCase));
        return Membership.ValidName(source.DatasetName) && source.AfterUtc == (replay?.AfterUtc ?? plan.AfterUtc) &&
            ValidChanges(source.Changes, source.AfterUtc, plan.ThroughUtc) &&
            (replay?.SnapshotUtc is { } snapshot
                ? ValidChanges(source.SinceSnapshot, snapshot, plan.ThroughUtc) : source.SinceSnapshot is { Length: 0 });
    }

    private static bool ValidChanges(EncFeatureChange[]? changes, DateTime after, DateTime through) =>
        changes is { Length: <= 100_000 } && changes.All(c => c is not null && Guid.TryParse(c.FeatureId, out _) &&
            c.Code is { Length: > 0 and <= 200 } && c.EditedAtUtc.Kind == DateTimeKind.Utc &&
            c.EditedAtUtc > after && c.EditedAtUtc <= through && c.Paths is { Length: > 0 and <= 500 } &&
            c.Paths.All(p => p is { Length: > 0 and <= 1000 }));

}