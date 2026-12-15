using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogueAPI.Production.WorkflowConflict;

namespace ProductCatalogueAPI.Production;

public sealed partial class PackageWorkflow
{
    /// <summary>Reserve once for the unaccepted subset. A lost preparation response requires reconciliation.</summary>
    private async Task<Guid> Publish(Session sql, PackageRow p, SendToIcEncMode mode) {
        Require(mode == SendToIcEncMode.Live || mode == SendToIcEncMode.Simulation && environment.IsDevelopment());
        var transfers = p.Products.Where(x => !x.Accepted).Select(x => new PublicationInput(Guid.NewGuid(), x.DatasetName, x.Spec,
            x.Current!.Edition, x.Current.Update, x.Current.CandidateId) { Mode = mode }).ToArray();
        var id = await Queue(sql, p.Bathymetric ? PublishBathymetricSurface : PublishDataset, new(p.Identities, Publication: transfers, Mode: mode), p.PackageId);
        foreach (var t in transfers)
            await sql.Exec("""
                INSERT dbo.CandidateDelivery(delivery_id,candidate_id,job_id,mode) VALUES(@DeliveryId,@CandidateId,@id,@mode);
                UPDATE dbo.Candidate SET status=@status WHERE candidate_id=@CandidateId
                """, new { t.DeliveryId, t.CandidateId, id, mode, status = LifecycleStatus.InTransit });
        return id;
    }

    private static Task<int> MarkIncomplete(Session sql, Job job) => sql.Exec("""
        UPDATE c SET status=@status FROM dbo.Candidate c JOIN dbo.CandidateDelivery d ON d.candidate_id=c.candidate_id
        WHERE d.job_id=@JobId AND d.state=0;
        UPDATE dbo.CandidateDelivery SET state=@state WHERE job_id=@JobId AND state=0
        """, new {
        job.JobId,
        status = job.Prepared ? LifecycleStatus.InTransit : LifecycleStatus.ReadyForDistribution,
        state = job.Prepared ? DeliveryState.Uncertain : DeliveryState.Absent
    });

    /// <summary>Transport failure after preparation is uncertain even if the worker observed an exception.</summary>
    private async Task Transfers(Session sql, PackageRow p, Job job, PublicationOutcome[] outcomes) {
        var assigned = job.Plan.Publication!;
        Require(job.Prepared && outcomes.Length == assigned.Length && outcomes.All(x => x != null) &&
            assigned.All(t => outcomes.Count(x => x.DeliveryId == t.DeliveryId) == 1));
        foreach (var transfer in assigned) {
            var sent = outcomes.Single(x => x.DeliveryId == transfer.DeliveryId).Delivered;
            var simulate = sent && transfer.Mode == SendToIcEncMode.Simulation;
            Require(await sql.Exec("""
                UPDATE dbo.CandidateDelivery SET state=@state,completed_at_utc=CASE WHEN @sent=1 THEN SYSUTCDATETIME() END,
                    decision=CASE WHEN @simulate=1 THEN 0 END, notice_reference=CASE WHEN @simulate=1 THEN @reference END,
                    acknowledged_at_utc=CASE WHEN @simulate=1 THEN SYSUTCDATETIME() END
                WHERE delivery_id=@DeliveryId AND job_id=@JobId AND candidate_id=@CandidateId AND state=0
                """, new {
                transfer.DeliveryId,
                job.JobId,
                transfer.CandidateId,
                sent,
                simulate,
                state = sent ? DeliveryState.Delivered : DeliveryState.Uncertain,
                reference = $"SIMULATION-{transfer.DeliveryId:N}"
            }) == 1);
            if (simulate) await SetStatus(sql, transfer.CandidateId, LifecycleStatus.AcceptedForDistribution);
        }
        var current = await sql.Load(p.PackageId);
        if (current.Accepted) await Register(sql, current);
    }

    private static Task<int> SetStatus(Session sql, Guid id, LifecycleStatus status) =>
        sql.Exec("UPDATE dbo.Candidate SET status=@status WHERE candidate_id=@id AND outcome IS NULL", new { id, status });

    internal static bool Reference(string? text) => text is { Length: > 0 and <= 128 } &&
        !text.StartsWith("SIMULATION-", StringComparison.OrdinalIgnoreCase) && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '#' or '/');

    /// <summary>An empty acknowledgement retires only rejected attempts. A notice records a verified provider decision.</summary>
    private async Task<Guid?> Acknowledge(Session sql, PackageRow p, DeliveryNotice? notice, string actor) {
        if (notice is null) {
            var rejected = p.Products.Where(x => x.Transfer?.Decision == DeliveryDecision.Rejected).ToArray();
            Require(rejected.Length > 0);
            foreach (var x in rejected) {
                await sql.Record(p.PackageId, "RejectionAcknowledged", actor, x.ProductId);
                await sql.Retire(x, CandidateOutcome.Rejected, true);
            }
            return null;
        }
        var product = p.Products.SingleOrDefault(x => x.Transfer?.DeliveryId == notice.DeliveryId) ?? throw new WorkflowConflict();
        var c = product.Current!;
        Require(product.Transfer is { State: DeliveryState.Delivered, Decision: null, Mode: "Live" } &&
            c.Edition == notice.Edition && c.Update == notice.Update && Reference(notice.NoticeReference) &&
            Enum.IsDefined(notice.Decision) && notice.Reason?.Length is not > 500);
        Require(await sql.Exec("""
            UPDATE dbo.CandidateDelivery SET decision=@Decision,notice_reference=@NoticeReference,reason=@Reason,acknowledged_at_utc=SYSUTCDATETIME()
            WHERE delivery_id=@DeliveryId AND decision IS NULL AND NOT EXISTS
                (SELECT 1 FROM dbo.CandidateDelivery WHERE notice_reference=@NoticeReference)
            """, notice) == 1);
        await SetStatus(sql, c.CandidateId, notice.Decision == DeliveryDecision.Accepted ? LifecycleStatus.AcceptedForDistribution : LifecycleStatus.Rejected);
        var current = await sql.Load(p.PackageId);
        return current.Accepted ? await Register(sql, current) : null;
    }

    internal Task<bool> Reconcile(Guid jobId, Guid deliveryId, TransferResolution resolution, string actor, CancellationToken token) =>
        store.Run(token, async sql => {
            var j = await sql.JobById(jobId);
            Require(j.IsPublication && j.FinishedAtUtc.HasValue && resolution.WorkerStopped && resolution.Received.HasValue && Reference(resolution.EvidenceReference));
            var transfer = j.Plan.Publication!.SingleOrDefault(t => t.DeliveryId == deliveryId) ?? throw new WorkflowConflict();
            var received = resolution.Received == true;
            Require(!received || transfer.Mode == SendToIcEncMode.Live);
            var state = received ? DeliveryState.Delivered : DeliveryState.Absent;
            var args = new { jobId, deliveryId, transfer.CandidateId, state, resolution.EvidenceReference, received };
            if (await sql.Find<Guid?>("""
                SELECT delivery_id FROM dbo.CandidateDelivery WHERE job_id=@jobId AND delivery_id=@deliveryId
                    AND state=@state AND evidence_reference=@EvidenceReference
                """, args) != null) return true;
            Require(await sql.Exec("""
                UPDATE dbo.CandidateDelivery SET state=@state,evidence_reference=@EvidenceReference,
                    completed_at_utc=CASE WHEN @received=1 THEN SYSUTCDATETIME() END
                WHERE job_id=@jobId AND delivery_id=@deliveryId AND state=1 AND candidate_id=@CandidateId AND
                    EXISTS(SELECT 1 FROM dbo.Product WHERE current_candidate_id=@CandidateId)
                """, args) == 1);
            if (!received) await SetStatus(sql, transfer.CandidateId, LifecycleStatus.ReadyForDistribution);
            await sql.Record(j.PackageId!.Value, "TransferReconciled", actor);
            return true;
        });

    private Task<Guid> Register(Session sql, PackageRow p) {
        Require(p.Accepted && !p.Jobs.Any(j => j.JobType == CatalogueDataset));
        var mode = Enum.Parse<SendToIcEncMode>(p.Primary.Transfer!.Mode);
        return Queue(sql, CatalogueDataset, new(p.Identities, Mode: mode), p.PackageId);
    }

    private static async Task<AcceptedBathymetricPublication> BathymetricPlan(Session sql, ProductRow product) {
        var c = product.Current!;
        var evidence = await sql.One<string>("SELECT registration_evidence FROM dbo.Candidate WHERE candidate_id=@CandidateId", new { c.CandidateId });
        return new(product.DatasetName, c.CandidateId, product.Transfer!.DeliveryId, c.BaseEdition, c.Edition, c.SourceThroughUtc,
            Enum.Parse<SendToIcEncMode>(product.Transfer.Mode), JsonSerializer.Deserialize<BathymetricValidatedEvidence>(evidence)!);
    }

    private static Task<string> Yaml(Session sql, Guid? snapshot) =>
        sql.One<string>("SELECT dataset_yaml FROM dbo.EncSnapshot WHERE snapshot_id=@snapshot", new { snapshot });

    private static async Task<byte[]> Artifact(Session sql, Guid candidate, string kind, Guid? artifact = null) {
        var file = await sql.One<StoredFile>("SELECT content,sha256 FROM dbo.CandidateArtifact WHERE candidate_id=@candidate AND kind=@kind AND (@artifact IS NULL OR artifact_id=@artifact)",
            new { candidate, kind, artifact });
        Require(Convert.ToHexString(SHA256.HashData(file.Content)) == file.Sha256);
        return file.Content;
    }
    private sealed record StoredFile(byte[] Content, string Sha256);

    /// <summary>Only the assigned worker can obtain immutable input, including a delivery-specific exchange set.</summary>
    internal Task<byte[]> Input(Guid id, JobInputRequest request, string actor, CancellationToken token) => store.Run(token, async sql => {
        var job = await sql.JobById(id);
        job.Check(request.Lease, actor, await sql.Now());
        Require(job.PackageId != null);
        var p = await Fence(sql, job, catalogue.Members);
        if (job.IsPublication) {
            Require(job.Prepared && request.DeliveryId.HasValue);
            var transfer = job.Plan.Publication!.SingleOrDefault(t => t.DeliveryId == request.DeliveryId) ?? throw new WorkflowConflict();
            return await Artifact(sql, transfer.CandidateId, "ExchangeSet");
        }
        Require(request.DeliveryId == null);
        if (job.Plan.Member is { } member)
            return job.JobType == ValidateDataset ? await Artifact(sql, member.CandidateId, "ExchangeSet", member.ExchangeSetId)
                : Encoding.Unicode.GetBytes(await Yaml(sql, member.SnapshotId));
        Require(job.JobType == CatalogueDataset);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true)) {
            async Task Put(string name, byte[] bytes) {
                await using var target = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                await target.WriteAsync(bytes, token);
            }
            var c = p.Primary.Current!;
            if (p.Bathymetric) {
                var plan = await BathymetricPlan(sql, p.Primary);
                await Put("bathymetric-plan.json", JsonSerializer.SerializeToUtf8Bytes(plan));
                await Put("exchange.zip", await Artifact(sql, c.CandidateId, "ExchangeSet"));
                await Put("validation.vld", await Artifact(sql, c.CandidateId, "ValidationReport"));
            }
            else {
                var peer = p.Products.SingleOrDefault(x => x.Spec == "S57");
                var other = peer?.Current;
                var plan = new AcceptedEncPublication(p.PackageId, peer?.DatasetName, other?.Edition ?? 0, other?.Update ?? 0,
                    p.PackageName, c.Edition, c.Update, c.SourceThroughUtc.UtcDateTime, other?.BaseEdition ?? 0, other?.BaseUpdate ?? 0, c.BaseEdition, c.BaseUpdate) {
                    S101CandidateId = c.CandidateId,
                    S57CandidateId = other?.CandidateId ?? Guid.Empty,
                    S57DetectedAtUtc = other?.SourceThroughUtc.UtcDateTime ?? c.SourceThroughUtc.UtcDateTime,
                    Mode = job.Plan.Mode
                };
                await Put("plan.json", JsonSerializer.SerializeToUtf8Bytes(plan));
                await Put("dataset.yaml", Encoding.UTF8.GetBytes(await Yaml(sql, c.SnapshotId)));
                await Put("index", await Artifact(sql, c.CandidateId, "CompilerIndex"));
                await Put("signature", await Artifact(sql, c.CandidateId, "CatalogueSignature"));
            }
        }
        return buffer.ToArray();
    }, true);

    /// <summary>Verify the separate native commit before finalizing SQL. Retrying uses the same identities and evidence.</summary>
    private async Task Confirm(Job job, CancellationToken token) {
        if (job.Plan.Mode == SendToIcEncMode.Simulation) { Require(environment.IsDevelopment()); return; }
        Require(job.Plan.Mode == SendToIcEncMode.Live);
        var observed = await catalogue.ObserveAsync(token);
        var proof = await store.Run<(BathymetricRegistrationIdentity? Bathy, EncEvidence? Enc)>(token, async sql => {
            var p = await Fence(sql, job, observed);
            Require(Membership.Matches(p, observed, true));
            if (p.Bathymetric) {
                var b = await BathymetricPlan(sql, p.Primary);
                return (new(b.CandidateId, b.DeliveryId, b.DatasetName, b.PublishedEdition, b.Edition, b.ThroughUtc, (int)b.Mode,
                    b.Evidence.Metadata.IssueDate, b.Evidence.Metadata.NotForNavigation, b.Evidence.ExchangeSha256, b.Evidence.ReportSha256), null);
            }
            var c = p.Primary.Current!;
            Task<string> Digest(string kind) => sql.One<string>("SELECT sha256 FROM dbo.CandidateArtifact WHERE candidate_id=@CandidateId AND kind=@kind", new { c.CandidateId, kind });
            return (null, new(c.CandidateId, p.Products.SingleOrDefault(x => x.Spec == "S57")?.CurrentCandidateId ?? Guid.Empty, p.PackageName,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(await Yaml(sql, c.SnapshotId)))), await Digest("CompilerIndex"), await Digest("CatalogueSignature")));
        }, true);
        Require(proof.Bathy != null ? await catalogue.HasBathymetricRegistrationAsync(proof.Bathy, token) : await catalogue.HasEncRegistrationAsync(proof.Enc!, token));
    }

    private static async Task FinalizeRegistration(Session sql, Job job, PackageRow p) {
        var live = job.Plan.Mode == SendToIcEncMode.Live;
        await sql.Record(p.PackageId, live ? "Catalogued" : "Simulated", job.WorkerSid!);
        foreach (var x in p.Products) {
            var c = x.Current!;
            if (live) await sql.Exec("""
                UPDATE dbo.Product SET published_edition=@Edition,published_update=@Update WHERE current_candidate_id=@CandidateId
                """, new { c.Edition, c.Update, c.CandidateId });
            await sql.Retire(x, live ? CandidateOutcome.Catalogued : CandidateOutcome.Simulated);
        }
        var through = p.Products.Min(x => x.Current!.SourceThroughUtc);
        await sql.ClearThrough(p.PackageId, through);
        if (live) {
            var replay = p.Bathymetric || p.Products.All(x => x.Current!.SourceThroughUtc == through) ? (DateTimeOffset?)null : through;
            await sql.Exec("UPDATE dbo.Package SET replay_from_utc=@replay,catalogue_conflict=0 WHERE package_id=@PackageId", new { replay, p.PackageId });
        }
        else if (p.Bathymetric) {
            // Preserve a replay boundary without looping simulated production on every scan.
            await sql.Exec("UPDATE dbo.Package SET replay_from_utc=@through WHERE package_id=@PackageId", new { through, p.PackageId });
        }
    }
}