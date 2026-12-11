using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler.Execution;
using ProductCatalogue.Scheduler.Execution.ENC;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogueAPI.Data.Models;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Verifies the export stage selection without starting ArcGIS or a compiler process.</summary>
public sealed class ExportJobTests
{
    /// <summary>A member compilation uses only the leased YAML input and its independently reserved version.</summary>
    /// <param name="specification">ENC member specification assigned by the API.</param>
    [Theory]
    [InlineData(ProductSpecification.S101)]
    [InlineData(ProductSpecification.S57)]
    public async Task MemberCompilationUsesReservedInput(ProductSpecification specification) {
        const string yaml = "CellName: 101DK001.000";
        var job = CreateJob(specification);
        var root = EncMemberWorkspace.GetWorkspacePath(job.Lease.LeaseId);
        var downloads = 0;
        using var http = new HttpClient(new InputHandler(async (request, token) => {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/jobs/{job.JobId:D}/input", request.RequestUri!.AbsolutePath);
            Assert.Equal(job.Lease, (await request.Content!.ReadFromJsonAsync<JobInputRequest>(cancellationToken: token))!.Lease);
            downloads++;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.Unicode.GetBytes(yaml)) };
        })) { BaseAddress = new Uri("https://test.invalid/") };
        using var source = new EncSourceReader(new ConfigurationBuilder().Build());
        var compiler = new RecordingCompiler();
        var export = new ExportJob(new ProductCatalogueClient(http), new EncSnapshotBuilder(source, NullLogger<EncSnapshotBuilder>.Instance), compiler, NullLogger<ExportJob>.Instance);
        try {
            var result = await export.RunAsync(job, new JobLeaseStatus(TimeSpan.FromMinutes(2)), default);
            Assert.Equal(1, downloads);
            var request = Assert.IsType<ExportEngineRequest>(compiler.Request);
            Assert.Equal(job.EncMember!.DatasetName, request.DatasetName);
            Assert.Equal(job.EncMember.SourceDatasetName, request.SourceDatasetName);
            Assert.Equal(specification, request.ProductSpecification);
            Assert.Equal(2, request.Edition);
            Assert.Equal(0, request.Update);
            Assert.Equal(root, request.OutputRoot);
            Assert.Equal(yaml, request.DatasetYaml);
            Assert.Equal(yaml, await File.ReadAllTextAsync(Path.Combine(root, "source.yaml"), Encoding.Unicode));
            Assert.Null(result.Request);
            Assert.Null(result.ValidationPassed);
            var part = Assert.Single(result.Parts!);
            Assert.Equal("ExchangeSet", part.Kind);
            Assert.Equal("exchange.zip", part.Name);
            Assert.Equal(new byte[] { 1, 2, 3 }, part.Content);
        }
        finally {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A snapshot plan takes precedence over member compilation and fails closed if the source reader is not initialized.</summary>
    [Fact]
    public async Task SnapshotPlanDoesNotDownloadCompilerInput() {
        var job = CreateJob(ProductSpecification.S101);
        var plan = new JobLeaseStatus(TimeSpan.FromMinutes(2)) {
            Snapshot = new("101DK001", 2, false, [], null, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var downloads = 0;
        using var http = new HttpClient(new InputHandler((_, _) => {
            downloads++;
            throw new InvalidOperationException("Unexpected compiler input request.");
        })) { BaseAddress = new Uri("https://test.invalid/") };
        using var source = new EncSourceReader(new ConfigurationBuilder().Build());
        var compiler = new RecordingCompiler();
        var export = new ExportJob(new ProductCatalogueClient(http), new EncSnapshotBuilder(source, NullLogger<EncSnapshotBuilder>.Instance), compiler, NullLogger<ExportJob>.Instance);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => export.RunAsync(job, plan, default));
        Assert.Equal("The ENC source reader is unavailable.", failure.Message);
        Assert.Equal(0, downloads);
        Assert.Null(compiler.Request);
        Assert.False(Directory.Exists(EncMemberWorkspace.GetWorkspacePath(job.Lease.LeaseId)));
    }

    /// <summary>Creates a fixed, valid member reservation with an isolated lease identity.</summary>
    private static ClaimedJob CreateJob(ProductSpecification specification) =>
        new(Guid.NewGuid(), ScheduledJobType.ExportDataset, new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), TimeSpan.FromMinutes(2), 1) {
            EncMember = new(Guid.NewGuid(), "101DK001", specification == ProductSpecification.S101 ? "101DK001" : "DK001", specification.ToString(), Guid.NewGuid(), 1, 0, 2, 0, "version", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), null)
        };

    /// <summary>Captures compiler inputs and returns a deterministic artifact instead of invoking external tools.</summary>
    private sealed class RecordingCompiler : IExportEngine
    {
        internal ExportEngineRequest? Request { get; private set; }
        public ExportEngineKind Kind => ExportEngineKind.IsoIec8211;
        public bool Supports(ProductSpecification productSpecification) => productSpecification is ProductSpecification.S101 or ProductSpecification.S57;
        public Task<ExportEngineResult> ExportAsync(ExportEngineRequest request, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            Request = request;
            return Task.FromResult(new ExportEngineResult(request.OutputRoot, [new(ProductArtifactKind.ExchangeSet, "exchange.zip", "application/zip", [1, 2, 3])]));
        }
        public Task DeleteOutputAsync(ExportOutputIdentity output, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>Handles the exact input request in memory without a network connection.</summary>
    private sealed class InputHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
