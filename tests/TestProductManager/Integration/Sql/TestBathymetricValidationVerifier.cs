using System.Security.Cryptography;
using System.Text;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.BathymetricSurfaces;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Test-only fixture proving receipt hash binding and API workflow, not real technical validation.</summary>
internal sealed class TestBathymetricValidationVerifier : IBathymetricValidationVerifier
{
    /// <summary>Creates the synthetic report used only by isolated integration tests.</summary>
    internal static byte[] Report(byte[] exchange) => Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(exchange)));

    /// <inheritdoc/>
    public Task<BathymetricRegistrationMetadata?> VerifyAsync(BathymetricExportPlan plan, ReadOnlyMemory<byte> exchangeSet,
        ReadOnlyMemory<byte> validationReport, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<BathymetricRegistrationMetadata?>(validationReport.Span.SequenceEqual(Report(exchangeSet.ToArray()))
            ? new(new DateOnly(2026, 12, 1), false) : null);
    }
}
