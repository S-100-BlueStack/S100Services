using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Repositories;

namespace TestProductCatalogueAPI;

/// <summary>Skips SQL tests unless an operator explicitly supplies a disposable-test server connection.</summary>
public sealed class DpcSqlFactAttribute : FactAttribute
{
    public DpcSqlFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DpcSqlDatabase.ConnectionVariable))) Skip = DpcSqlDatabase.SkipReason; }
}

/// <summary>Uses the same explicit SQL opt-in for each transactional outcome case.</summary>
public sealed class DpcSqlTheoryAttribute : TheoryAttribute
{
    public DpcSqlTheoryAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DpcSqlDatabase.ConnectionVariable))) Skip = DpcSqlDatabase.SkipReason; }
}

/// <summary>Creates and drops only its own unique database; never migrates or clears the supplied connection's database.</summary>
internal sealed class DpcSqlDatabase : IAsyncDisposable
{
    internal const string ConnectionVariable = "PRODUCTCATALOGUE_DPC_SQL_TEST_CONNECTION";
    internal const string SkipReason = "Set PRODUCTCATALOGUE_DPC_SQL_TEST_CONNECTION to an authorized test SQL Server (Initial Catalog=master); tests create and drop a unique database.";
    private readonly string _master;
    private readonly string _databaseName = "ProductCatalogue_DpcTests_" + Guid.NewGuid().ToString("N");
    private readonly string _connection;
    internal readonly ProductRepository Workflows;
    internal readonly EncPackageRepository Packages;
    private DpcSqlDatabase(string master) {
        var builder = new SqlConnectionStringBuilder(master);
        if (!string.Equals(builder.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DPC SQL tests require an explicitly authorized test server connection with Initial Catalog=master.");
        builder.ApplicationName = "ProductCatalogue DPC isolated regression tests";
        _master = builder.ConnectionString;
        builder.InitialCatalog = _databaseName;
        _connection = builder.ConnectionString;
        var factory = new Factory(_connection);
        Workflows = new(factory);
        Packages = new(factory);
    }
    internal ProductCatalogueAPI.Services.Scheduling.ScheduledJobRepository CreateScheduledJobs() =>
        new(ConnectionFactory, Microsoft.Extensions.Options.Options.Create(new ProductCatalogueAPI.Services.Scheduling.ScheduledJobOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ProductCatalogueAPI.Services.Scheduling.ScheduledJobRepository>.Instance);

    internal ProductCatalogueAPI.Services.Artifacts.ProductArtifactQuery CreateArtifactQuery() => new(new Factory(_connection));

    internal EncPackageRepository CreateEncPackageRepository() => Packages;

    internal DbConnectionFactory ConnectionFactory => new Factory(_connection);


    internal static async Task<DpcSqlDatabase> CreateAsync() {
        var db = new DpcSqlDatabase(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        using (var connection = new SqlConnection(db._master))
            await connection.ExecuteAsync($"CREATE DATABASE [{db._databaseName}];");
        try {
            var directory = Path.Combine(AppContext.BaseDirectory, "DpcMigrations");
            await db.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(directory, "Create-All-Tables.sql")));
            return db;
        }
        catch { await db.DisposeAsync(); throw; }
    }
    internal Task ExecuteAsync(string sql, object? parameters = null) => ExecuteCoreAsync(sql, parameters);
    private async Task ExecuteCoreAsync(string sql, object? parameters) { using var connection = new SqlConnection(_connection); await connection.ExecuteAsync(sql, parameters); }
    internal async Task<T> QueryAsync<T>(string sql, object? parameters = null) { using var connection = new SqlConnection(_connection); return await connection.QuerySingleAsync<T>(sql, parameters); }
    private sealed class Factory(string connection) : DbConnectionFactory(new ConfigurationBuilder().Build()) { public override IDbConnection Create() => new SqlConnection(connection); }
    public async ValueTask DisposeAsync() {
        // The generated identifier contains only a fixed prefix and a GUID; caller input cannot enter DDL identifiers.
        using var connection = new SqlConnection(_master);
        await connection.ExecuteAsync($"IF DB_ID('{_databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}]; END;");
    }
}
