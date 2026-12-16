using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Binds transport and decision evidence to the originally reserved candidate.</summary>
internal sealed class DeliveryRepository(SqlSession db)
{
    internal Task Reserve(PublicationInput transfer, Guid id, SendToIcEncMode mode) =>
        db.Exec("""
            INSERT dbo.CandidateDelivery(delivery_id,candidate_id,job_id,mode) VALUES(@DeliveryId,@CandidateId,@id,@mode);
            UPDATE dbo.Candidate SET status=@status WHERE candidate_id=@CandidateId
            """, new { transfer.DeliveryId, transfer.CandidateId, id, mode, status = LifecycleStatus.InTransit });

    internal Task MarkIncomplete(Guid jobId, LifecycleStatus status, DeliveryState state) =>
        db.Exec("""
            UPDATE c SET status=@status FROM dbo.Candidate c JOIN dbo.CandidateDelivery d ON d.candidate_id=c.candidate_id
            WHERE d.job_id=@jobId AND d.state=0;
            UPDATE dbo.CandidateDelivery SET state=@state WHERE job_id=@jobId AND state=0
            """, new { jobId, status, state });

    internal Task<int> RecordTransfer(Guid jobId, PublicationInput transfer, bool sent, bool simulate) =>
        db.Exec("""
            UPDATE dbo.CandidateDelivery SET state=@state,completed_at_utc=CASE WHEN @sent=1 THEN SYSUTCDATETIME() END,
                decision=CASE WHEN @simulate=1 THEN 0 END, notice_reference=CASE WHEN @simulate=1 THEN @reference END,
                acknowledged_at_utc=CASE WHEN @simulate=1 THEN SYSUTCDATETIME() END
            WHERE delivery_id=@DeliveryId AND job_id=@jobId AND candidate_id=@CandidateId AND state=0
            """, new { transfer.DeliveryId, jobId, transfer.CandidateId, sent, simulate, state = sent ? DeliveryState.Delivered : DeliveryState.Uncertain,
                reference = $"SIMULATION-{transfer.DeliveryId:N}" });

    internal Task<int> RecordNotice(DeliveryNotice notice) =>
        db.Exec("""
            UPDATE dbo.CandidateDelivery SET decision=@Decision,notice_reference=@NoticeReference,reason=@Reason,acknowledged_at_utc=SYSUTCDATETIME()
            WHERE delivery_id=@DeliveryId AND decision IS NULL AND NOT EXISTS
                (SELECT 1 FROM dbo.CandidateDelivery WHERE notice_reference=@NoticeReference)
            """, notice);

    /// <summary>Replay of an identical reconciliation must not generate a second event.</summary>
    internal Task<Guid?> FindResolution(Guid jobId, Guid deliveryId, DeliveryState state, string evidenceReference) =>
        db.Find<Guid?>("""
            SELECT delivery_id FROM dbo.CandidateDelivery WHERE job_id=@jobId AND delivery_id=@deliveryId
                AND state=@state AND evidence_reference=@evidenceReference
            """, new { jobId, deliveryId, state, evidenceReference });

    internal Task<int> Resolve(Guid jobId, Guid deliveryId, Guid candidateId, DeliveryState state, string evidenceReference, bool received) =>
        db.Exec("""
            UPDATE dbo.CandidateDelivery SET state=@state,evidence_reference=@evidenceReference,
                completed_at_utc=CASE WHEN @received=1 THEN SYSUTCDATETIME() END
            WHERE job_id=@jobId AND delivery_id=@deliveryId AND state=1 AND candidate_id=@candidateId AND
                EXISTS(SELECT 1 FROM dbo.Product WHERE current_candidate_id=@candidateId)
            """, new { jobId, deliveryId, candidateId, state, evidenceReference, received });
}
