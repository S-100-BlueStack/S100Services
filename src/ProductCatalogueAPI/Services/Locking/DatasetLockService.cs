using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using ProductCatalogueAPI.Data.Database;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogueAPI.Services.Locking
{
    /// <summary>Builds the shared lock key for one canonical product track.</summary>
    public static class ProductTrackLockKey
    {
        /// <summary>Returns a stable key that distinguishes dataset name and product specification.</summary>
        /// <param name="datasetName">The dataset name whose track is being changed.</param>
        /// <param name="productSpecification">The independently versioned product specification.</param>
        /// <returns>A normalized dataset/specification lock key.</returns>
        public static string For(string datasetName, ProductSpecification productSpecification) {
            if (string.IsNullOrWhiteSpace(datasetName))
                throw new ArgumentException("A dataset name is required.", nameof(datasetName));

            return $"{datasetName.Trim().ToUpperInvariant()}-{productSpecification}";
        }
    }

    public interface IDatasetLockService
    {
        Task<IAsyncDisposable?> TryAcquireAsync(
            string datasetName,
            CancellationToken cancellationToken = default
        );
    }

    /// <summary>Serializes exact workflows across all API instances using transaction-scoped SQL locks.</summary>
    public sealed class DatasetLockService(DbConnectionFactory connections) : IDatasetLockService
    {
        /// <inheritdoc/>
        public async Task<IAsyncDisposable?> TryAcquireAsync(string datasetName, CancellationToken cancellationToken = default) {
            if (string.IsNullOrWhiteSpace(datasetName))
                throw new ArgumentException("A workflow lock key is required.", nameof(datasetName));

            var connection = (SqlConnection)connections.Create();
            SqlTransaction? transaction = null;
            var acquired = false;
            try {
                await connection.OpenAsync(cancellationToken);
                transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
                var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(datasetName.Trim().ToUpperInvariant())));
                var result = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
                    DECLARE @Result int;
                    EXEC @Result = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
                        @LockOwner = 'Transaction', @LockTimeout = 0;
                    SELECT @Result;
                    """, new { Resource = $"ProductCatalogue:Workflow:{digest}" }, transaction, cancellationToken: cancellationToken));
                if (result == -1)
                    return null;
                if (result < 0)
                    throw new InvalidOperationException("The System database did not grant a workflow lock.");
                acquired = true;
                return new SqlLockHandle(connection, transaction);
            }
            finally {
                if (!acquired) {
                    if (transaction is not null)
                        await transaction.DisposeAsync();
                    await connection.DisposeAsync();
                }
            }
        }

        private sealed class SqlLockHandle(SqlConnection connection, SqlTransaction transaction) : IAsyncDisposable
        {
            private int _disposed;

            public async ValueTask DisposeAsync() {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;
                try {
                    await transaction.DisposeAsync();
                }
                finally {
                    await connection.DisposeAsync();
                }
            }
        }
    }

    public sealed class DatasetLockedException(string datasetName)
        : Exception($"Dataset '{datasetName}' is already being processed.");
}
