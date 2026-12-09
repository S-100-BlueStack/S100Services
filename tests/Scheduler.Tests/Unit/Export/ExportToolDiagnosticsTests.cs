using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace TestProductCatalogueAPI.Unit.Export;

/// <summary>Verifies configuration and launch diagnostics without starting Java or installed compiler processes.</summary>
public sealed class ExportToolDiagnosticsTests
{
    /// <summary>Mapper and S-57 compiler paths use configured values while keeping compatibility defaults when absent.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PipelinePathsAreReadFromConfiguration(bool mapper) {
        var configuration = new ConfigurationManager();
        var key = mapper ? ExportToolConfiguration.MapperExecutablePathKey : ExportToolConfiguration.S57ExecutablePathKey;
        string Resolve() => mapper ? ExportToolConfiguration.ResolveMapperExecutablePath(configuration) : ExportToolConfiguration.ResolveS57ExecutablePath(configuration);
        Assert.Equal(mapper ? ExportToolConfiguration.DefaultMapperExecutablePath : ExportToolConfiguration.DefaultS57ExecutablePath, Resolve());
        configuration[key] = @"D:\ExportTools\custom.exe";
        Assert.Equal(@"D:\ExportTools\custom.exe", Resolve());
        configuration[key] = string.Empty;
        Assert.Equal(string.Empty, Resolve());
    }

    /// <summary>Every tool reports its actual path and UTC file modification time without executing it.</summary>
    [Theory]
    [InlineData("s100compiler.exe")]
    [InlineData("s100mapper.exe")]
    [InlineData("s57compiler.exe")]
    public void LaunchDiagnosticsIdentifyTheExecutableAndModifiedTime(string fileName) {
        var directory = Path.Combine(Path.GetTempPath(), "export-tools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try {
            var path = Path.Combine(directory, fileName);
            File.WriteAllText(path, "diagnostic fixture, never executed");
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc));
            var expectedModified = File.GetLastWriteTimeUtc(path);
            var logger = new RecordingLogger();

            ExportToolDiagnostics.LogBeforeLaunch(logger, path, "101DK001");

            var entry = Assert.Single(logger.Entries.Where(entry => entry.Level == LogLevel.Information));
            Assert.Equal(fileName, entry.Properties["CompilerName"]);
            Assert.Equal(Path.GetFullPath(path), entry.Properties["ExecutablePath"]);
            Assert.Equal(expectedModified, entry.Properties["LastModifiedUtc"]);
            Assert.Equal("101DK001", entry.Properties["DatasetName"]);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Missing inherited options are diagnostic warnings and cannot block export.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingJavaOptionsProduceAWarning(string? value) {
        var logger = new RecordingLogger();
        ExportToolDiagnostics.WarnIfJavaOptionsMissing(logger, value, "101DK001");
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Entries).Level);
    }

    /// <summary>The Java option value is never included in diagnostic output.</summary>
    [Fact]
    public void ConfiguredJavaOptionsAreNotLogged() {
        var logger = new RecordingLogger();
        ExportToolDiagnostics.WarnIfJavaOptionsMissing(logger, "-Dprivate.setting=sensitive", "101DK001");
        Assert.Empty(logger.Entries);
    }

    /// <summary>Both streams are logged only through the enclosing export failure path.</summary>
    [Fact]
    public async Task FailedExportLogsBothStreams() {
        using var stdout = new StringReader("compiler diagnostic");
        using var stderr = new StringReader("parser error");
        var output = await ExportToolDiagnostics.CaptureOutputAsync(stdout, CancellationToken.None);
        var error = await ExportToolDiagnostics.CaptureOutputAsync(stderr, CancellationToken.None);
        var logger = new RecordingLogger();
        ExportToolDiagnostics.LogFailedTools(logger, "101DK001", [new("s100compiler.exe", output, error)]);
        Assert.Collection(logger.Entries,
            entry => {
                Assert.Equal(LogLevel.Error, entry.Level);
                Assert.Equal("stdout", entry.Properties["StreamName"]);
                Assert.Equal("compiler diagnostic", entry.Properties["CompilerOutput"]);
            },
            entry => {
                Assert.Equal(LogLevel.Error, entry.Level);
                Assert.Equal("stderr", entry.Properties["StreamName"]);
                Assert.Equal("parser error", entry.Properties["CompilerOutput"]);
            });
    }

    /// <summary>Both failure streams respect the display limit without losing the final diagnostic or exposing credentials.</summary>
    [Fact]
    public async Task FailedExportLimitsDisplayedOutputPerStream() {
        var text = string.Concat(Enumerable.Repeat("verbose compiler progress\n", 200)) +
            "PrivateKey: test-key-material\nlast compiler error";
        using var reader = new StringReader(text);
        var output = await ExportToolDiagnostics.CaptureOutputAsync(reader, CancellationToken.None);
        Assert.Equal((long)text.Length, output.CharacterCount);
        Assert.True(output.Text.Length > ExportToolDiagnostics.MaximumLoggedOutputCharacters);
        var logger = new RecordingLogger();

        ExportToolDiagnostics.LogFailedTools(logger, "101DK001", [new("s100compiler.exe", output, output)]);

        Assert.Equal(2, logger.Entries.Count);
        Assert.All(logger.Entries, entry => {
            var logged = Assert.IsType<string>(entry.Properties["CompilerOutput"]);
            Assert.Equal(ExportToolDiagnostics.MaximumLoggedOutputCharacters, logged.Length);
            Assert.StartsWith("[truncated]\n", logged);
            Assert.EndsWith("last compiler error", logged);
            Assert.DoesNotContain("test-key-material", logged);
        });
    }

    /// <summary>Large output is drained but bounded, retaining the final complete diagnostic line.</summary>
    [Fact]
    public async Task LargeOutputRetainsFinalDiagnostic() {
        var text = new string('x', ExportToolDiagnostics.MaximumOutputCharacters * 3) + "\nlast compiler error";
        using var reader = new StringReader(text);
        var output = await ExportToolDiagnostics.CaptureOutputAsync(reader, CancellationToken.None);
        Assert.Equal((long)text.Length, output.CharacterCount);
        Assert.Contains("truncated", output.Text);
        Assert.EndsWith("last compiler error", output.Text);
        Assert.True(output.Text.Length <= ExportToolDiagnostics.MaximumOutputCharacters + 12);
    }

    /// <summary>Credential lines are redacted without hiding subsequent parser diagnostics.</summary>
    [Fact]
    public async Task CredentialDiagnosticIsSuppressed() {
        using var reader = new StringReader("Picked up JAVA_TOOL_OPTIONS: -Dpassword=secret-value\ncompiler error");
        var output = await ExportToolDiagnostics.CaptureOutputAsync(reader, CancellationToken.None);
        Assert.Contains("[diagnostic suppressed: possible credentials]", output.Text);
        Assert.DoesNotContain("secret-value", output.Text);
        Assert.EndsWith("compiler error", output.Text);
    }

    /// <summary>Inline signing metadata must not be copied from compiler diagnostics into the shared developer log.</summary>
    [Theory]
    [InlineData("PrivateKey: test-key-material")]
    [InlineData("Certificate: test-key-material")]
    public async Task SigningMetadataIsRedacted(string line) {
        using var reader = new StringReader(line + "\ncompiler error");
        var output = await ExportToolDiagnostics.CaptureOutputAsync(reader, CancellationToken.None);
        Assert.DoesNotContain("test-key-material", output.Text);
        Assert.EndsWith("compiler error", output.Text);
    }

    /// <summary>Failure inventory identifies unexpected output layouts without inspecting generated contents.</summary>
    [Fact]
    public void FailureLogsMessageAndGeneratedFileNamesBeforeCleanup() {
        var directory = Path.Combine(Path.GetTempPath(), "export-inventory-" + Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(directory, "unexpected");
        Directory.CreateDirectory(nested);
        try {
            File.WriteAllBytes(Path.Combine(nested, "101DK001.000"), [1, 2, 3]);
            var logger = new RecordingLogger();
            ExportToolDiagnostics.LogFailure(logger, new InvalidOperationException("Expected output missing"), directory, "101DK001");
            var failure = Assert.Single(logger.Entries.Where(entry => entry.Level == LogLevel.Error));
            Assert.Equal("Expected output missing", failure.Properties["ExceptionMessage"]);
            var inventory = Assert.Single(logger.Entries.Where(entry => entry.Level == LogLevel.Warning));
            Assert.Equal(1, inventory.Properties["FilesListed"]);
            Assert.Contains(Path.Combine("unexpected", "101DK001.000") + " (3 bytes)", Assert.IsType<string>(inventory.Properties["GeneratedFiles"]));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Captures structured diagnostic properties without configuring the application's global logger.</summary>
    private sealed class RecordingLogger : ILogger
    {
        internal List<(LogLevel Level, IReadOnlyDictionary<string, object?> Properties)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, ((IEnumerable<KeyValuePair<string, object?>>)(object)state!).ToDictionary(pair => pair.Key, pair => pair.Value)));
    }
}
