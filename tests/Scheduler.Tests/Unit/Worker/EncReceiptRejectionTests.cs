using System.Net;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Tests the bounded receipt-error protocol without a live API or compiler.</summary>
public sealed class EncReceiptRejectionTests
{
    /// <summary>A recognized rejection is reported without retrying the HTTP call or exposing the response body.</summary>
    [Fact]
    public async Task RecognizedBadRequestReturnsTypedRejection() {
        using var handler = new RejectionHandler(EncReceiptRejection.InvalidExchangeSetVersion);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.invalid/") };
        var client = new ProductCatalogueClient(http);
        var exception = await Assert.ThrowsAsync<ProductCatalogueClient.EncReceiptRejectedException>(() => client.CompleteEncAsync(Job(), null, [], default));
        Assert.Equal(EncReceiptRejection.InvalidExchangeSetVersion, exception.Reason);
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.DoesNotContain("do-not-log", exception.Message);
        Assert.Equal(1, handler.Requests);
    }

    /// <summary>Unknown or absent rejection codes remain ordinary HTTP errors.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("password=do-not-log")]
    public async Task UnrecognizedBadRequestDoesNotBecomePermanent(string? reason) {
        using var handler = new RejectionHandler(reason);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.invalid/") };
        var client = new ProductCatalogueClient(http);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.CompleteEncAsync(Job(), null, [], default));
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.DoesNotContain("do-not-log", exception.Message);
        Assert.Equal(1, handler.Requests);
    }

    /// <summary>Only validated content errors suppress job-level retries.</summary>
    [Theory]
    [InlineData(EncReceiptRejection.InvalidExchangeSetVersion, true)]
    [InlineData(EncReceiptRejection.InvalidExchangeSetManifest, true)]
    [InlineData(EncReceiptRejection.InvalidArtifactMetadata, true)]
    [InlineData(EncReceiptRejection.CatalogueSignatureMismatch, true)]
    [InlineData(EncReceiptRejection.InvalidForm, false)]
    [InlineData(EncReceiptRejection.ArtifactReadError, false)]
    public void RejectionClassificationSeparatesContentFromReadErrors(string reason, bool permanent) {
        Assert.True(EncReceiptRejection.IsKnown(reason));
        Assert.Equal(permanent, EncReceiptRejection.IsPermanent(reason));
    }

    private static ClaimedJob Job() => new(Guid.NewGuid(), ScheduledJobType.ExportDataset,
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), TimeSpan.FromMinutes(2), 1);

    private sealed class RejectionHandler(string? reason) : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Requests++;
            var response = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("password=do-not-log") };
            if (reason is not null)
                response.Headers.TryAddWithoutValidation(EncReceiptRejection.HeaderName, reason);
            return Task.FromResult(response);
        }
    }
}
