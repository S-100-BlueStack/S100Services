using ProductCatalogueAPI.Services.History;

namespace TestProductCatalogueAPI.Unit.Persistence;

public class ProductHistorySchemaContractTests
{
    [Fact]
    public void FreshSchemaLengthsMatchCentralPersistenceContract()
    {
        var create = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DpcMigrations", "Create-All-Tables.sql"));
        var fields = new Dictionary<string, int> {
            ["DatasetName"] = ProductHistoryEventContract.DatasetNameMaxLength,
            ["EventType"] = ProductHistoryEventContract.EventTypeMaxLength,
            ["Outcome"] = ProductHistoryEventContract.OutcomeMaxLength,
            ["Code"] = ProductHistoryEventContract.CodeMaxLength,
            ["SafeMessage"] = ProductHistoryEventContract.SafeMessageMaxLength,
            ["CorrelationId"] = ProductHistoryEventContract.CorrelationIdMaxLength,
            ["JobId"] = ProductHistoryEventContract.JobIdMaxLength,
            ["ExportTarget"] = ProductHistoryEventContract.ExportTargetMaxLength,
            ["OperationMetadataJson"] = ProductHistoryEventContract.OperationMetadataJsonMaxLength
        };

        foreach (var field in fields)
            Assert.Contains($"[{field.Key}] nvarchar({field.Value})", create);
        Assert.Contains("UNIQUE NONCLUSTERED ([OperationId] ASC)", create);
        Assert.Contains("product_state_history_id uniqueidentifier NOT NULL", create);
    }
}
