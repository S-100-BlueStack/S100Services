using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Operations;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace TestProductCatalogueAPI;

/// <summary>Verifies exact rejection and retry transitions against the disposable System database.</summary>
public sealed class EncPackageFailureSqlTests
{
    /// <summary>A sibling can be accepted before or after rejection retirement without losing its revision or delivery.</summary>
    [DpcSqlTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedDecisionPreservesSiblingEvidence(bool siblingAlreadyAccepted) {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        if (siblingAlreadyAccepted)
            Assert.NotNull(await db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Accepted));
        Assert.NotNull(await db.AcknowledgeAsync(seed, ProductSpecification.S57, IcEncDecision.Rejected));
        var cutoff = DpcRunFixture.Utc(12).AddTicks(1234567);
        var result = await db.Packages.TryAcknowledgeFailureAsync(DpcRunFixture.Source, seed.Package.Id, [seed.S57Delivery!.Value], "test operator", cutoff);

        Assert.Equal(EncPackageFailureAcknowledgementStatus.Acknowledged, result.Status);
        Assert.Equal(cutoff, result.AcknowledgedAtUtc);
        Assert.Equal(cutoff, await db.QueryAsync<DateTime?>("SELECT MAX(occurred_at_utc) FROM dbo.ProductStateHistory WHERE error_code = @Code;", new { Code = EncPackageFailureRules.HistoryCode }));
        Assert.NotNull(await db.Packages.GetByIdAsync(seed.Package.Id));
        var s101 = (await db.Workflows.GetTrackAsync(DpcRunFixture.Source, ProductSpecification.S101))!;
        var s57 = (await db.Workflows.GetTrackAsync(DpcRunFixture.S57, ProductSpecification.S57))!;
        Assert.Equal(siblingAlreadyAccepted ? ProductState.AcceptedForDistribution : ProductState.InTransit, s101.State);
        Assert.Equal(1, s101.CandidateEdition);
        Assert.Equal(ProductState.ChangesDetected, s57.State);
        Assert.Null(s57.CandidateEdition);
        Assert.Equal(6, s57.NextNewEdition);
        Assert.Equal(4, s57.PublishedEdition);
        if (!siblingAlreadyAccepted)
            Assert.NotNull(await db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Accepted));
        Assert.Equal("Accepted", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery WHERE delivery_id = @Id;", new { Id = seed.S101Delivery }));
        Assert.Equal("Rejected", await db.QueryAsync<string>("SELECT status FROM dbo.ProductIcEncDelivery WHERE delivery_id = @Id;", new { Id = seed.S57Delivery }));
        Assert.Empty(await db.Acknowledgements.GetPendingAsync(default));

        var retry = await db.Packages.TryAcknowledgeFailureAsync(DpcRunFixture.Source, seed.Package.Id, [seed.S57Delivery!.Value], "retry operator", DpcRunFixture.Utc(16));
        Assert.Equal(EncPackageFailureAcknowledgementStatus.AlreadyAcknowledged, retry.Status);
        Assert.Equal(cutoff, retry.AcknowledgedAtUtc);
    }

    /// <summary>A simulated mailbox processing error keeps original evidence and is retried independently of the pair.</summary>
    [DpcSqlFact]
    public async Task FailedSimulationIsRetriedWithoutAWorkflowGate() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        var message = new ValidationEmailMessage("simulation", "<simulation@example.invalid>", "simulation@example.invalid",
            new DateTimeOffset(DpcRunFixture.Utc(11)), "Synthetic acceptance", "SIMULATION", [], false, null, true, null) { SimulationWorkflow = true };
        await db.Mailbox.InsertAsync(ValidationEmailRepository.SimulationMailboxKey, message, default);
        var id = await db.QueryAsync<Guid>("SELECT inbound_id FROM dbo.IcEncInboundEmail;");
        await db.Mailbox.FailedAsync(id, default, workflowSimulation: true);
        Assert.Equal("SIMULATION_DECISION_RETRY", (await db.Mailbox.ListAsync("Pending", null, true, default)).Single().ErrorCode);
        Assert.Equal(message.Id, (await db.Mailbox.GetMessageAsync(id, default))!.Id);
        Assert.Empty(await db.Mailbox.PendingAsync(true, default));
        await db.ExecuteAsync("UPDATE dbo.IcEncInboundEmail SET next_attempt_at_utc = DATEADD(day, -1, SYSUTCDATETIME());");
        Assert.Equal(id, Assert.Single(await db.Mailbox.PendingAsync(true, default)));
        Assert.Null((await db.Packages.GetByIdAsync(seed.Package.Id))!.ErrorMessage);
        Assert.Equal(EncPackageFailureAcknowledgementStatus.Conflict,
            (await db.Packages.TryAcknowledgeFailureAsync(DpcRunFixture.Source, seed.Package.Id, [seed.S101Delivery!.Value], "operator", DpcRunFixture.Utc(12))).Status);
    }

    /// <summary>A failure during the second rejected member's retirement rolls back the first member and the receipt.</summary>
    [DpcSqlFact]
    public async Task TwoRejectionsAreRetiredAtomically() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var seed = await db.SeedAsync();
        Assert.NotNull(await db.AcknowledgeAsync(seed, ProductSpecification.S101, IcEncDecision.Rejected));
        Assert.NotNull(await db.AcknowledgeAsync(seed, ProductSpecification.S57, IcEncDecision.Rejected));
        await db.ExecuteAsync("""
            CREATE TRIGGER dbo.FailFailureAcknowledgement ON dbo.ProductExportTrack AFTER UPDATE AS
            IF EXISTS (SELECT 1 FROM inserted WHERE product_specification = 'S57' AND candidate_edition IS NULL)
                THROW 51203, 'Injected second member acknowledgement failure', 1;
            """);
        await Assert.ThrowsAsync<SqlException>(() => db.Packages.TryAcknowledgeFailureAsync(DpcRunFixture.Source, seed.Package.Id, [seed.S101Delivery!.Value, seed.S57Delivery!.Value], "operator", DpcRunFixture.Utc(12)));
        Assert.NotNull(await db.Packages.GetByIdAsync(seed.Package.Id));
        Assert.Equal(2, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ProductExportTrack WHERE candidate_edition IS NOT NULL;"));
        Assert.Null(await db.QueryAsync<DateTime?>("SELECT MAX(occurred_at_utc) FROM dbo.ProductStateHistory WHERE error_code = @Code;", new { Code = EncPackageFailureRules.HistoryCode }));
    }
}
