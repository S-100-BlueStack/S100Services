using Dapper;
using Microsoft.Data.SqlClient;

namespace ProductCatalogueAPI.Data.Repositories;

/// <summary>Scoped access to parameterized queries. Never retain a session after its transaction completes.</summary>
internal sealed class SqlSession(SqlConnection db, SqlTransaction tx, CancellationToken token)
{
    private CommandDefinition Cmd(string sql, object? args) => new(sql, args, tx, cancellationToken: token);
    internal Task<int> Exec(string sql, object? args = null) => db.ExecuteAsync(Cmd(sql, args));
    internal Task<T> One<T>(string sql, object? args = null) => db.QuerySingleAsync<T>(Cmd(sql, args));
    internal Task<T?> Find<T>(string sql, object? args = null) => db.QuerySingleOrDefaultAsync<T>(Cmd(sql, args));
    internal async Task<T[]> Rows<T>(string sql, object? args = null) => (await db.QueryAsync<T>(Cmd(sql, args))).ToArray();
    internal Task<DateTimeOffset> Now() => One<DateTimeOffset>("SELECT CONVERT(datetimeoffset(7),SYSUTCDATETIME())");
    internal Task<SqlMapper.GridReader> Multiple(string sql, object args) => db.QueryMultipleAsync(Cmd(sql, args));
}
