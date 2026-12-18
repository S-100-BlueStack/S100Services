using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using ProductCatalogueAPI.Data.Models;
using Microsoft.Extensions.Configuration;
using YamlDotNet.RepresentationModel;

namespace TestProductCatalogueAPI.Unit.Export
{
    [CollectionDefinition(nameof(CompilerProcessConfiguration), DisableParallelization = true)]
    public sealed class CompilerProcessConfiguration;

    [Collection(nameof(CompilerProcessConfiguration))]
    public sealed class S100CompilerConfigurationTests : IDisposable
    {
        private const string EnvironmentVariableName = "S100Compiler__ExecutablePath";
        private const string CertificateVariable = "Metadata.Certificate";
        private const string PrivateKeyVariable = "Metadata.PrivateKey";
        private readonly string? _originalEnvironmentValue;
        private readonly string? _originalCertificate;
        private readonly string? _originalPrivateKey;
        private readonly string _temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            $"product-catalogue-compiler-{Guid.NewGuid():N}"
        );

        public S100CompilerConfigurationTests() {
            _originalEnvironmentValue = Environment.GetEnvironmentVariable(EnvironmentVariableName);
            _originalCertificate = Environment.GetEnvironmentVariable(CertificateVariable);
            _originalPrivateKey = Environment.GetEnvironmentVariable(PrivateKeyVariable);
            Environment.SetEnvironmentVariable(EnvironmentVariableName, null);
            Environment.SetEnvironmentVariable(CertificateVariable, null);
            Environment.SetEnvironmentVariable(PrivateKeyVariable, null);
            Directory.CreateDirectory(_temporaryRoot);
        }

        [Fact]
        public void S100CompilerConfiguration_UsesConfiguredExecutablePath() {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationManager();
            configuration[S100CompilerConfiguration.ExecutablePathKey] = @"D:\Tools\s100compiler.exe";

            var path = S100CompilerConfiguration.ResolveExecutablePath(configuration);

            Assert.Equal(@"D:\Tools\s100compiler.exe", path);
        }

        [Fact]
        public void S100CompilerConfiguration_UsesCompatibilityDefault() {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationManager();

            var path = S100CompilerConfiguration.ResolveExecutablePath(configuration);

            Assert.Equal(S100CompilerConfiguration.CompatibilityDefaultExecutablePath, path);
            Assert.Equal(@"C:\Program Files\s100compiler\s100compiler.exe", path);
        }

        [Fact]
        public void S100CompilerConfiguration_InvalidExecutableFailsExportPrerequisite() {
            var invalidPath = Path.Combine(_temporaryRoot, "missing", "s100compiler.exe");
            var engine = CreateExportEngine(invalidPath);

            var exception = Assert.Throws<S100CompilerPrerequisiteException>(
                engine.EnsureS100CompilerAvailable
            );

            Assert.Equal(S100CompilerContract.UnavailableCode, exception.Code);
            Assert.Equal(S100CompilerContract.UnavailableMessage, exception.Message);
            Assert.DoesNotContain(invalidPath, exception.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void S100CompilerConfiguration_BlankConfiguredExecutableFailsExportPrerequisite() {
            var engine = CreateExportEngine("   ");

            var exception = Assert.Throws<S100CompilerPrerequisiteException>(
                engine.EnsureS100CompilerAvailable
            );

            Assert.Equal(S100CompilerContract.UnavailableCode, exception.Code);
            Assert.Equal(S100CompilerContract.UnavailableMessage, exception.Message);
            Assert.Equal(0, engine.ProcessStartCalls);
        }

        [Fact]
        public void S100CompilerConfiguration_NonExecutableFileFailsBeforeProcessStart() {
            var invalidPath = Path.Combine(_temporaryRoot, "s100compiler.txt");
            File.WriteAllText(invalidPath, "not an executable");
            var engine = CreateExportEngine(invalidPath);

            Assert.Throws<S100CompilerPrerequisiteException>(
                engine.EnsureS100CompilerAvailable
            );

            Assert.Equal(0, engine.ProcessStartCalls);
        }

        /// <summary>Checks every local export prerequisite before the Scheduler advertises its export capability.</summary>
        [Fact]
        public void ExportStartupRequiresBothToolsAndPipelineFiles() {
            var compiler = Path.Combine(_temporaryRoot, "s100compiler.exe");
            var mapper = Path.Combine(_temporaryRoot, "s100mapper.exe");
            var s57Compiler = Path.Combine(_temporaryRoot, "s57compiler.exe");
            File.WriteAllText(compiler, "compiler fixture");
            var engine = new IsoIec8211ExportEngine(NullLogger<IsoIec8211ExportEngine>.Instance, _temporaryRoot, compiler, mapper, s57Compiler);

            Assert.Contains("S100Mapper:ExecutablePath", Assert.Throws<InvalidOperationException>(engine.EnsureExportToolsAvailable).Message);
            File.WriteAllText(mapper, "mapper fixture");
            Assert.Contains("S57Compiler:ExecutablePath", Assert.Throws<InvalidOperationException>(engine.EnsureExportToolsAvailable).Message);
            File.WriteAllText(s57Compiler, "compiler fixture");
            Assert.Contains("ArtifactsPath", Assert.Throws<InvalidOperationException>(engine.EnsureExportToolsAvailable).Message);
            File.WriteAllText(Path.Combine(_temporaryRoot, "101_FC_2.0.0.xml"), "catalogue fixture");
            File.WriteAllText(Path.Combine(_temporaryRoot, "pipeline-S101-S57.yaml"), "pipeline fixture");
            // File presence is sufficient for readiness; startup must not launch or parse these fixtures.
            engine.EnsureExportToolsAvailable();
        }

        [Fact]
        public void S100CompilerConfiguration_EnvironmentOverrideWins() {
            File.WriteAllText(
                Path.Combine(_temporaryRoot, "appsettings.json"),
                "{\"S100Compiler\":{\"ExecutablePath\":\"C:\\\\base\\\\s100compiler.exe\"}}"
            );
            const string environmentPath = @"D:\Configured\s100compiler.exe";
            Environment.SetEnvironmentVariable(EnvironmentVariableName, environmentPath);

            var configuration = new ConfigurationBuilder().SetBasePath(_temporaryRoot)
                .AddJsonFile("appsettings.json").AddEnvironmentVariables().Build();
            var path = S100CompilerConfiguration.ResolveExecutablePath(configuration);

            Assert.Equal(environmentPath, path);
        }

        [Fact]
        public async Task InvalidCompilerPathDoesNotStartProcessOrCreateExportOutput() {
            var invalidPath = Path.Combine(_temporaryRoot, "missing", "s100compiler.exe");
            var outputPath = Path.Combine(_temporaryRoot, "output");
            var engine = CreateExportEngine(invalidPath);

            await Assert.ThrowsAsync<S100CompilerPrerequisiteException>(() =>
                engine.ExportAsync(new ExportEngineRequest("101DK001", ProductSpecification.S101, 1, 0, outputPath, "dataset-yaml"))
            );

            Assert.Equal(0, engine.ProcessStartCalls);
            Assert.False(Directory.Exists(outputPath));
        }

        /// <summary>Guards against deleting an earlier candidate before a missing compiler is detected.</summary>
        [Fact]
        public async Task InvalidCompilerPathPreservesExistingCandidateOutput() {
            var outputPath = Path.Combine(_temporaryRoot, "output");
            var candidateDirectory = ExportOutputPath.GetCandidateDirectory(outputPath, "101DK001", ProductSpecification.S101, 1, 0);
            Directory.CreateDirectory(candidateDirectory);
            var existingFile = Path.Combine(candidateDirectory, "existing.txt");
            await File.WriteAllTextAsync(existingFile, "existing candidate");
            var engine = CreateExportEngine(Path.Combine(_temporaryRoot, "missing.exe"));

            await Assert.ThrowsAsync<S100CompilerPrerequisiteException>(() => engine.ExportAsync(new ExportEngineRequest("101DK001", ProductSpecification.S101, 1, 0, outputPath, "dataset-yaml")));

            Assert.Equal("existing candidate", await File.ReadAllTextAsync(existingFile));
            Assert.Equal(0, engine.ProcessStartCalls);
        }

        /// <summary>Checks that the migrated engine uses the override and keeps process-start errors safe.</summary>
        [Fact]
        public async Task ConfiguredCompilerIsUsedAndStartFailureDoesNotExposeTechnicalDetails() {
            var executablePath = Path.Combine(_temporaryRoot, "configured.exe");
            // The overridden process boundary prevents this fixture from ever being executed.
            await File.WriteAllTextAsync(executablePath, "compiler fixture");
            await File.WriteAllTextAsync(Path.Combine(_temporaryRoot, "101_FC_2.0.0.xml"), "catalogue fixture");
            var engine = CreateExportEngine(executablePath);
            engine.EnsureS100CompilerAvailable();
            Assert.Equal(0, engine.ProcessStartCalls);

            var exception = await Assert.ThrowsAsync<S100CompilerPrerequisiteException>(() => engine.ExportAsync(new ExportEngineRequest("101DK001", ProductSpecification.S101, 1, 0, Path.Combine(_temporaryRoot, "output"), "dataset-yaml")));

            Assert.Equal(1, engine.ProcessStartCalls);
            Assert.Equal(Path.GetFullPath(executablePath), engine.LastStartInfo!.FileName);
            Assert.Equal(S100CompilerContract.UnavailableCode, exception.Code);
            Assert.Equal(S100CompilerContract.UnavailableMessage, exception.Message);
            Assert.Null(exception.InnerException);
            Assert.DoesNotContain(executablePath, exception.Message, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Preserves the original source and existing metadata while injecting both environment values at the compiler boundary.</summary>
        [Fact]
        public async Task S101CompilerReceivesSigningMetadataAndDeletesCredentialBearingInputOnFailure() {
            const string certificate = "fixture-cert : # text\nsecond line";
            const string privateKey = "fixture-key\r\nsecond line";
            Environment.SetEnvironmentVariable(CertificateVariable, certificate);
            Environment.SetEnvironmentVariable(PrivateKeyVariable, privateKey);

            var executable = Path.Combine(_temporaryRoot, "configured.exe");
            await File.WriteAllTextAsync(executable, "compiler fixture");
            await File.WriteAllTextAsync(Path.Combine(_temporaryRoot, "101_FC_2.0.0.xml"), "catalogue fixture");
            var engine = CreateExportEngine(executable);
            const string sourceYaml = "CellName: 101DK001.000\nMetadata:\n  Comment: preserved\n  Certificate: old-certificate\nFeatures: []\n";
            var request = new ExportEngineRequest("101DK001", ProductSpecification.S101, 1, 0, Path.Combine(_temporaryRoot, "output"), sourceYaml);

            await Assert.ThrowsAsync<S100CompilerPrerequisiteException>(() => engine.ExportAsync(request));

            Assert.Equal(1, engine.ProcessStartCalls);
            Assert.Equal(sourceYaml, request.DatasetYaml);
            Assert.NotNull(engine.CompilerInputYaml);
            var yaml = new YamlStream();
            using var reader = new StringReader(engine.CompilerInputYaml!);
            yaml.Load(reader);
            var root = Assert.IsType<YamlMappingNode>(Assert.Single(yaml.Documents).RootNode);
            var metadata = Assert.IsType<YamlMappingNode>(root.Children[new YamlScalarNode("Metadata")]);
            Assert.Equal(certificate, Assert.IsType<YamlScalarNode>(metadata.Children[new YamlScalarNode("Certificate")]).Value);
            Assert.Equal(privateKey, Assert.IsType<YamlScalarNode>(metadata.Children[new YamlScalarNode("PrivateKey")]).Value);
            Assert.Equal("preserved", Assert.IsType<YamlScalarNode>(metadata.Children[new YamlScalarNode("Comment")]).Value);
            Assert.IsType<YamlSequenceNode>(root.Children[new YamlScalarNode("Features")]);
            Assert.False(engine.LastStartInfo!.Environment.ContainsKey(CertificateVariable));
            Assert.False(engine.LastStartInfo.Environment.ContainsKey(PrivateKeyVariable));
            Assert.False(File.Exists(Path.Combine(engine.LastStartInfo.WorkingDirectory, "temp_101DK001.yaml")));
        }

        /// <summary>Creates a missing Metadata mapping and preserves an unconfigured input verbatim.</summary>
        [Fact]
        public void S101SigningMetadataSupportsMissingMetadataAndUnconfiguredCredentials() {
            const string source = "CellName: 101DK001.000\nFeatures: []\n";
            Assert.Equal(source, IsoIec8211ExportEngine.SetS101SigningMetadata(source, null, null));
            var signed = IsoIec8211ExportEngine.SetS101SigningMetadata(source, "certificate-fixture", "key-fixture");
            var yaml = new YamlStream();
            using var reader = new StringReader(signed);
            yaml.Load(reader);
            var root = Assert.IsType<YamlMappingNode>(Assert.Single(yaml.Documents).RootNode);
            var metadata = Assert.IsType<YamlMappingNode>(root.Children[new YamlScalarNode("Metadata")]);
            Assert.Equal("certificate-fixture", Assert.IsType<YamlScalarNode>(metadata.Children[new YamlScalarNode("Certificate")]).Value);
            Assert.Equal("key-fixture", Assert.IsType<YamlScalarNode>(metadata.Children[new YamlScalarNode("PrivateKey")]).Value);
        }

        /// <summary>A partial signing configuration must stop before any compiler runs.</summary>
        [Theory]
        [InlineData("certificate-fixture", null)]
        [InlineData(null, "key-fixture")]
        public async Task S101PartialSigningConfigurationDoesNotStartCompiler(string? certificate, string? privateKey) {
            Environment.SetEnvironmentVariable(CertificateVariable, certificate);
            Environment.SetEnvironmentVariable(PrivateKeyVariable, privateKey);
            var executable = Path.Combine(_temporaryRoot, "configured.exe");
            await File.WriteAllTextAsync(executable, "compiler fixture");
            var engine = CreateExportEngine(executable);
            var outputPath = Path.Combine(_temporaryRoot, "output");
            var request = new ExportEngineRequest("101DK001", ProductSpecification.S101, 1, 0, outputPath, "CellName: 101DK001.000");

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ExportAsync(request));

            Assert.Contains(CertificateVariable, error.Message);
            Assert.Contains(PrivateKeyVariable, error.Message);
            Assert.DoesNotContain("certificate-fixture", error.Message);
            Assert.DoesNotContain("key-fixture", error.Message);
            Assert.Equal(0, engine.ProcessStartCalls);
            Assert.False(Directory.Exists(outputPath));
        }

        public void Dispose() {
            Environment.SetEnvironmentVariable(EnvironmentVariableName, _originalEnvironmentValue);
            Environment.SetEnvironmentVariable(CertificateVariable, _originalCertificate);
            Environment.SetEnvironmentVariable(PrivateKeyVariable, _originalPrivateKey);
            Directory.Delete(_temporaryRoot, recursive: true);
        }

        /// <summary>Exercises the current ISO/IEC 8211 engine without invoking a real compiler.</summary>
        private RecordingExportEngine CreateExportEngine(string executablePath) => new(
            NullLogger<IsoIec8211ExportEngine>.Instance,
            _temporaryRoot,
            executablePath
        );

        private sealed class RecordingExportEngine(Microsoft.Extensions.Logging.ILogger<IsoIec8211ExportEngine> logger, string artifactsPath, string executablePath) : IsoIec8211ExportEngine(logger, artifactsPath, executablePath)
        {
            public int ProcessStartCalls { get; private set; }
            public ProcessStartInfo? LastStartInfo { get; private set; }
            public string? CompilerInputYaml { get; private set; }

            /// <inheritdoc/>
            protected override Process StartCompilerProcess(ProcessStartInfo startInfo) {
                ProcessStartCalls++;
                LastStartInfo = startInfo;
                var compilerInput = Directory.EnumerateFiles(startInfo.WorkingDirectory, "temp_*.yaml").SingleOrDefault();
                if (compilerInput is not null)
                    CompilerInputYaml = File.ReadAllText(compilerInput);
                throw new InvalidOperationException("The test must not start a process.");
            }
        }
    }
}
