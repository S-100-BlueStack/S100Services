using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Contracts;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ProductCatalogue.Scheduler.Execution;

/// <summary>
/// Encodes S-101 directly and maps S-101 source YAML to the existing S-57 compiler pipeline.
/// </summary>
/// <param name="logger">Receives compiler diagnostics without exposing internal paths to API callers.</param>
/// <param name="artifactsPath">Contains the feature catalogue and S-57 mapping pipeline.</param>
/// <param name="s100CompilerExecutablePath">The configured S-101 compiler executable.</param>
/// <param name="s100MapperExecutablePath">The configured S-101 to S-57 mapper executable.</param>
/// <param name="s57CompilerExecutablePath">The configured S-57 compiler executable.</param>
public class IsoIec8211ExportEngine(ILogger<IsoIec8211ExportEngine> logger, string artifactsPath, string s100CompilerExecutablePath = S100CompilerConfiguration.CompatibilityDefaultExecutablePath, string s100MapperExecutablePath = ExportToolConfiguration.DefaultMapperExecutablePath, string s57CompilerExecutablePath = ExportToolConfiguration.DefaultS57ExecutablePath) : IExportEngine
{
    private const string CertificateEnvironmentVariable = "Metadata.Certificate";
    private const string PrivateKeyEnvironmentVariable = "Metadata.PrivateKey";

    private readonly string _s100MapperExecutablePath = s100MapperExecutablePath;
    private readonly string _s57CompilerExecutablePath = s57CompilerExecutablePath;
    private readonly ILogger<IsoIec8211ExportEngine> _logger = logger;
    private readonly string _artifactsPath = artifactsPath;
    private readonly string _s100CompilerExecutablePath = s100CompilerExecutablePath;

    /// <summary>Checks the configured S-101 executable without creating output or starting a process.</summary>
    /// <exception cref="S100CompilerPrerequisiteException">The configured path is blank, invalid, missing, or not an executable path.</exception>
    public void EnsureS100CompilerAvailable() => _ = GetValidatedS100CompilerExecutablePath();

    /// <summary>Checks local prerequisites for both ENC export specifications without starting a compiler.</summary>
    /// <exception cref="InvalidOperationException">A required executable or pipeline input is unavailable.</exception>
    internal void EnsureExportToolsAvailable() {
        EnsureS100CompilerAvailable();
        if (!File.Exists(_s100MapperExecutablePath))
            throw new InvalidOperationException("Configure an available S100Mapper:ExecutablePath before enabling ENC export.");
        if (!File.Exists(_s57CompilerExecutablePath))
            throw new InvalidOperationException("Configure an available S57Compiler:ExecutablePath before enabling ENC export.");
        if (!File.Exists(Path.Combine(_artifactsPath, "101_FC_2.0.0.xml")) ||
            !File.Exists(Path.Combine(_artifactsPath, "pipeline-S101-S57.yaml")))
            throw new InvalidOperationException("ArtifactsPath must contain the S-101 feature catalogue and the S-57 mapping pipeline before enabling ENC export.");
    }

    /// <inheritdoc/>
    public ExportEngineKind Kind => ExportEngineKind.IsoIec8211;

    /// <inheritdoc/>
    public bool Supports(ProductSpecification productSpecification) => productSpecification is ProductSpecification.S57 or ProductSpecification.S101;

    /// <inheritdoc/>
    public Task<ExportEngineResult> ExportAsync(ExportEngineRequest request, CancellationToken cancellationToken = default) => request.ProductSpecification switch {
        ProductSpecification.S101 => ExportS101Async(request, cancellationToken),
        ProductSpecification.S57 => ExportS57Async(request, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(request), request.ProductSpecification, "ISO/IEC 8211 supports only S-57 and S-101.")
    };

    /// <inheritdoc/>
    public Task DeleteOutputAsync(ExportOutputIdentity output, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = ExportOutputPath.GetCandidateDirectory(output.OutputRoot, output.DatasetName, output.ProductSpecification, output.Edition, output.Update);
        if (output.ProductSpecification == ProductSpecification.S101 && output.Update > 0) {
            var updatePath = Path.Combine(ExportOutputPath.GetS101DatasetFilesDirectory(output.OutputRoot, output.DatasetName, output.Edition, output.Update), $"{output.DatasetName}.{output.Update:000}");
            if (File.Exists(updatePath))
                File.Delete(updatePath);
            return Task.CompletedTask;
        }

        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
        return Task.CompletedTask;
    }

    /// <summary>Compiles S-101 with signing credentials confined to the local compiler invocation.</summary>
    /// <param name="request">The reserved export and credential-free shared source YAML.</param>
    /// <param name="cancellationToken">Cancels preparation and compiler execution.</param>
    /// <returns>The verified exchange set, compiler index and catalogue signature.</returns>
    private async Task<ExportEngineResult> ExportS101Async(ExportEngineRequest request, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(request);
        // Validate before clearing candidate output so a configuration failure preserves existing files.
        var compilerExecutablePath = GetValidatedS100CompilerExecutablePath();
        var certificate = Environment.GetEnvironmentVariable(CertificateEnvironmentVariable);
        var privateKey = Environment.GetEnvironmentVariable(PrivateKeyEnvironmentVariable);
        var compilerYaml = SetS101SigningMetadata(request.DatasetYaml, certificate, privateKey);
        var hasSigningCredentials = !string.IsNullOrWhiteSpace(privateKey);
        var outputDirectory = ExportOutputPath.GetCandidateDirectory(request.OutputRoot, request.DatasetName, request.ProductSpecification, request.Edition, request.Update);
        var toolOutput = new List<ExportToolDiagnostics.ToolOutput>();
        try {
            PrepareOutputDirectory(request, outputDirectory);

            var featureCatalogue = Path.Combine(_artifactsPath, "101_FC_2.0.0.xml");
            if (!File.Exists(featureCatalogue))
                throw new FileNotFoundException("The S-101 feature catalogue was not found.", featureCatalogue);

            var inputPath = Path.Combine(outputDirectory, $"temp_{request.DatasetName}.yaml");
            var previousIndexPath = Path.Combine(outputDirectory, "prev.idx");
            var compilerIndexPath = Path.Combine(outputDirectory, $"{GetCompilerDatasetName(request.DatasetName)}_{request.Update:000}.idx");
            try {
                await File.WriteAllTextAsync(inputPath, compilerYaml, Encoding.UTF8, cancellationToken);

                var arguments = $"-f \"{inputPath}\" -c \"{featureCatalogue}\" -d \"{outputDirectory}\" -C \"{request.DatasetName}\" -l \"{compilerIndexPath}\"";
                if (!string.IsNullOrWhiteSpace(request.PreviousIndex)) {
                    await File.WriteAllTextAsync(previousIndexPath, request.PreviousIndex, Encoding.UTF8, cancellationToken);
                    arguments += $" -L \"{previousIndexPath}\"";
                }

                await RunProcessAsync(compilerExecutablePath, arguments, outputDirectory, request.DatasetName, toolOutput, cancellationToken, isS100Compiler: true);
            }
            finally {
                // Failed workspaces are normally retained. Never intentionally retain the private key in one.
                if (hasSigningCredentials)
                    File.Delete(inputPath);
            }

            var datasetDirectory = ExportOutputPath.GetS101DatasetFilesDirectory(request.OutputRoot, request.DatasetName, request.Edition, request.Update);
            var signaturePath = Path.Combine(ExportOutputPath.GetS101ExchangeSetDirectory(request.OutputRoot, request.DatasetName, request.Edition, request.Update), "CATALOG.SIGN");
            _logger.LogInformation("Verifying S-101 compiler output. DatasetName: {DatasetName}. ExpectedDatasetPath: {ExpectedDatasetPath}. ExpectedIndexPath: {ExpectedIndexPath}. ExpectedSignaturePath: {ExpectedSignaturePath}.",
                request.DatasetName, Path.Combine(datasetDirectory, $"{request.DatasetName}.{request.Update:000}"), compilerIndexPath, signaturePath);
            return await ReadS101ExportResultAsync(request, compilerIndexPath, cancellationToken);
        }
        catch (Exception exception) {
            // The compiler can echo arbitrary input, including a key without any recognizable credential marker.
            if (!hasSigningCredentials)
                ExportToolDiagnostics.LogFailedTools(_logger, request.DatasetName, toolOutput);
            else
                _logger.LogWarning("S-101 compiler output suppressed because signing credentials were supplied. DatasetName: {DatasetName}.", request.DatasetName);
            if (exception is not OperationCanceledException)
                ExportToolDiagnostics.LogFailure(_logger, exception, outputDirectory, request.DatasetName);
            throw;
        }
    }

    /// <summary>Adds the Scheduler's signing credentials to compiler-only YAML without changing the persisted snapshot.</summary>
    /// <param name="datasetYaml">The original S-101 source YAML.</param>
    /// <param name="certificate">The value of Metadata.Certificate, if configured.</param>
    /// <param name="privateKey">The value of Metadata.PrivateKey, if configured.</param>
    /// <returns>The original YAML when neither value is configured, or the YAML with both signing fields populated.</returns>
    /// <exception cref="InvalidOperationException">Only one signing credential is configured.</exception>
    /// <exception cref="InvalidDataException">The YAML document or its Metadata mapping is invalid.</exception>
    internal static string SetS101SigningMetadata(string datasetYaml, string? certificate, string? privateKey) {
        var hasCertificate = !string.IsNullOrWhiteSpace(certificate);
        var hasPrivateKey = !string.IsNullOrWhiteSpace(privateKey);
        if (!hasCertificate && !hasPrivateKey)
            return datasetYaml;
        if (hasCertificate != hasPrivateKey)
            throw new InvalidOperationException("Set both Metadata.Certificate and Metadata.PrivateKey in the Scheduler environment.");

        var yaml = new YamlStream();
        try {
            using var reader = new StringReader(datasetYaml);
            yaml.Load(reader);
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
                throw new InvalidDataException("S-101 compiler input must contain one YAML mapping.");

            var key = new YamlScalarNode("Metadata");
            YamlMappingNode metadata;
            if (!root.Children.TryGetValue(key, out var value)) {
                metadata = new YamlMappingNode();
                root.Add(key, metadata);
            }
            else if (value is YamlMappingNode existing) {
                metadata = existing;
            }
            else if (value is YamlScalarNode { Value: null or "" }) {
                metadata = new YamlMappingNode();
                root.Children[key] = metadata;
            }
            else {
                throw new InvalidDataException("S-101 compiler input Metadata must be a YAML mapping.");
            }

            // Quoted scalars preserve PEM line endings and prevent credentials from being interpreted as YAML syntax.
            metadata.Children[new YamlScalarNode("Certificate")] = new YamlScalarNode(certificate) { Style = ScalarStyle.DoubleQuoted };
            metadata.Children[new YamlScalarNode("PrivateKey")] = new YamlScalarNode(privateKey) { Style = ScalarStyle.DoubleQuoted };
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            yaml.Save(writer, assignAnchors: false);
            return writer.ToString();
        }
        catch (YamlException) {
            // The YAML library may include source text in exceptions; never propagate it with signing data.
            throw new InvalidDataException("Unable to prepare S-101 compiler signing metadata.");
        }
    }

    /// <summary>Reads the S-101 exchange set from the compiler's dataset-specific output layout.</summary>
    /// <remarks>Separated from process execution so output validation and archiving can be regression-tested without a compiler.</remarks>
    internal static async Task<ExportEngineResult> ReadS101ExportResultAsync(ExportEngineRequest request, string compilerIndexPath, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var outputDirectory = ExportOutputPath.GetCandidateDirectory(request.OutputRoot, request.DatasetName, request.ProductSpecification, request.Edition, request.Update);
        var datasetFilesDirectory = ExportOutputPath.GetS101DatasetFilesDirectory(request.OutputRoot, request.DatasetName, request.Edition, request.Update);
        var datasetPath = Path.Combine(datasetFilesDirectory, $"{request.DatasetName}.{request.Update:000}");
        var datasetFile = new FileInfo(datasetPath);
        if (!datasetFile.Exists || datasetFile.Length == 0)
            throw new CompilerOutputException($"The S-101 compiler did not create a non-empty dataset for '{request.DatasetName}'.");
        // An update must not archive only its .NNN while the existing edition's
        // .000 remains in an older compiler layout outside this exchange set.
        if (request.Update > 0) {
            var baseDataset = new FileInfo(Path.Combine(datasetFilesDirectory, $"{request.DatasetName}.000"));
            if (!baseDataset.Exists || baseDataset.Length == 0)
                throw new CompilerOutputException($"The S-101 exchange set is missing a non-empty base dataset for '{request.DatasetName}'.");
        }

        var s100Root = ExportOutputPath.GetS101ExchangeSetDirectory(request.OutputRoot, request.DatasetName, request.Edition, request.Update);
        var signaturePath = Path.Combine(s100Root, "CATALOG.SIGN");
        var index = await File.ReadAllBytesAsync(compilerIndexPath, cancellationToken);
        var signature = await File.ReadAllBytesAsync(signaturePath, cancellationToken);
        // Only S100_ROOT belongs in the exchange set; staging YAML and compiler indexes are separate artifacts.
        var exchangeSet = await CreateZipAsync(s100Root, cancellationToken, "S100_ROOT");
        // The worker removes the entire private workspace only after the API accepts the receipt.

        return new ExportEngineResult(outputDirectory, [
            new ExportEngineArtifact(ProductArtifactKind.CompilerIndex, Path.GetFileName(compilerIndexPath), "text/plain", index),
            new ExportEngineArtifact(ProductArtifactKind.CatalogueSignature, Path.GetFileName(signaturePath), "application/octet-stream", signature),
            new ExportEngineArtifact(ProductArtifactKind.ExchangeSet, $"{request.DatasetName}-{request.Edition}-{request.Update:000}.zip", "application/zip", exchangeSet)
        ]);
    }

    private async Task<ExportEngineResult> ExportS57Async(ExportEngineRequest request, CancellationToken cancellationToken) {
        ValidateRequest(request);
        // The current ENC workflow reserves complete new editions, not incremental S-57 updates.
        if (request.Update != 0)
            throw new NotSupportedException("The S-57 mapper pipeline supports complete base editions only.");
        var outputDirectory = Path.GetFullPath(ExportOutputPath.GetCandidateDirectory(request.OutputRoot, request.DatasetName, request.ProductSpecification, request.Edition, request.Update));
        var toolOutput = new List<ExportToolDiagnostics.ToolOutput>();
        try {
            PrepareOutputDirectory(request, outputDirectory);

            var featureCatalogue = Path.Combine(_artifactsPath, "101_FC_2.0.0.xml");
            var pipeline = Path.GetFullPath(Path.Combine(_artifactsPath, "pipeline-S101-S57.yaml"));
            if (!File.Exists(featureCatalogue) || !File.Exists(pipeline))
                throw new FileNotFoundException("The S-57 mapping pipeline artifacts were not found.");

            if (string.IsNullOrWhiteSpace(request.SourceDatasetName))
                throw new ArgumentException("An S-101 source dataset name resolved through ProductMapping is required for an S-57 export.", nameof(request));

            // A pair's S-101 and S-57 names may coincide. Keep mapper input outside the
            // output directory so an unchanged input cannot stand in for mapped output.
            var s101Yaml = Path.Combine(request.OutputRoot, $"{request.SourceDatasetName}.yaml");
            var s57Yaml = Path.Combine(outputDirectory, $"{request.DatasetName}.yaml");
            // The shared source retains its own S-101 edition; target version metadata belongs to the S-57 result.
            await File.WriteAllTextAsync(s101Yaml, request.DatasetYaml, Encoding.UTF8, cancellationToken);

            var mapperArguments = $"\"{s101Yaml}\" \"{s57Yaml}\" --fc \"{Path.GetFullPath(featureCatalogue)}\" --pipeline \"{pipeline}\"";
            // The pipeline includes relative rule files, so the mapper must start beside it.
            await RunProcessAsync(_s100MapperExecutablePath, mapperArguments, Path.GetDirectoryName(pipeline)!, request.DatasetName, toolOutput, cancellationToken);
            _logger.LogInformation("Verifying S-57 mapper output. DatasetName: {DatasetName}. ExpectedYamlPath: {ExpectedYamlPath}.", request.DatasetName, s57Yaml);
            if (!File.Exists(s57Yaml) || new FileInfo(s57Yaml).Length == 0)
                throw new CompilerOutputException($"The S-57 mapper did not create a non-empty YAML file for '{request.DatasetName}'.");

            var (rawMapperOutput, editionChanged) = await PrepareS57CompilerInputAsync(request, s57Yaml, cancellationToken);
            _logger.LogInformation("S-57 target edition assigned. DatasetName: {DatasetName}. Edition: {Edition}. Update: {Update}. MapperOutputPath: {MapperOutputPath}. CompilerInputPath: {CompilerInputPath}. EditionChanged: {EditionChanged}.",
                request.DatasetName, request.Edition, request.Update, rawMapperOutput, s57Yaml, editionChanged);

            // The compiler takes the versioned S-57 YAML path and the output directory.
            await RunProcessAsync(_s57CompilerExecutablePath, $"\"{s57Yaml}\" \"{outputDirectory}\"", outputDirectory, request.DatasetName, toolOutput, cancellationToken);
            _logger.LogInformation("Verifying S-57 compiler output. DatasetName: {DatasetName}. OutputDirectory: {OutputDirectory}. ExpectedBaseFile: {ExpectedBaseFile}. ExpectedDatasetFile: {ExpectedDatasetFile}.",
                request.DatasetName, outputDirectory, $"{request.DatasetName}.000", $"{request.DatasetName}.{request.Update:000}");
            return await ReadS57ExportResultAsync(request, cancellationToken);
        }
        catch (Exception exception) {
            ExportToolDiagnostics.LogFailedTools(_logger, request.DatasetName, toolOutput);
            if (exception is not OperationCanceledException)
                ExportToolDiagnostics.LogFailure(_logger, exception, outputDirectory, request.DatasetName);
            throw;
        }
    }

    /// <summary>Preserves the original mapped YAML and prepares the exact file consumed by the S-57 compiler.</summary>
    /// <param name="request">Reserved S-57 base edition and isolated lease workspace.</param>
    /// <param name="mappedPath">Mapper output path, which becomes the compiler input path.</param>
    /// <param name="cancellationToken">Cancels the preparation before the compiler starts.</param>
    /// <returns>Raw mapper output path and whether the compiler edition required a change.</returns>
    internal static async Task<(string RawMapperOutput, bool EditionChanged)> PrepareS57CompilerInputAsync(ExportEngineRequest request, string mappedPath, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.ProductSpecification != ProductSpecification.S57 || request.Update != 0)
            throw new ArgumentException("S-57 compiler input requires a complete base edition.", nameof(request));

        // The raw YAML stays outside the candidate directory, so it can never enter the delivered ZIP.
        var rawDirectory = Path.Combine(request.OutputRoot, "mapper-output");
        Directory.CreateDirectory(rawDirectory);
        var rawMapperOutput = Path.Combine(rawDirectory, $"{request.DatasetName}.yaml");
        File.Move(mappedPath, rawMapperOutput);
        var mappedYaml = await File.ReadAllTextAsync(rawMapperOutput, Encoding.UTF8, cancellationToken);
        var compilerYaml = SetS57CompilerEdition(mappedYaml, request.Edition);
        var changed = !string.Equals(mappedYaml, compilerYaml, StringComparison.Ordinal);
        cancellationToken.ThrowIfCancellationRequested();
        if (changed)
            await File.WriteAllTextAsync(mappedPath, compilerYaml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
        else
            File.Copy(rawMapperOutput, mappedPath); // Preserve the mapper's exact bytes when its edition already matches.
        return (rawMapperOutput, changed);
    }

    /// <summary>Assigns the independently reserved S-57 base edition to the mapper's target metadata.</summary>
    /// <param name="mappedYaml">Original S-57 mapper output, retained separately for inspection.</param>
    /// <param name="edition">Reserved positive S-57 edition number.</param>
    /// <returns>Compiler input with the target edition; source identity and feature data are not changed.</returns>
    /// <exception cref="InvalidDataException">The mapper output lacks its top-level scalar Edition or cannot be read.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The target edition is not positive.</exception>
    internal static string SetS57CompilerEdition(string mappedYaml, int edition) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(edition);
        using var reader = new StringReader(mappedYaml);
        var yaml = new YamlStream();
        try {
            // Use the existing structured metadata editor rather than replacing arbitrary YAML text.
            yaml.Load(reader);
        }
        catch (YamlDotNet.Core.YamlException) {
            // Parser exceptions may include source text containing signing metadata.
            throw new InvalidDataException("Unable to read the S-57 mapper output metadata.");
        }
        var key = new YamlScalarNode("Edition");
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root ||
            !root.Children.TryGetValue(key, out var value) || value is not YamlScalarNode current)
            throw new InvalidDataException("The S-57 mapper output must supply its top-level scalar Edition.");

        // The mapper's base-edition header uses the decimal form (for example 1.0).
        var reserved = edition.ToString(CultureInfo.InvariantCulture) + ".0";
        if (current.Value == reserved)
            return mappedYaml;

        current.Value = reserved;
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        yaml.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    /// <summary>Archives flat or nested S-57 compiler output beneath one transport-compatible ENC_ROOT.</summary>
    /// <param name="request">Exact candidate identity and compiler output location.</param>
    /// <param name="cancellationToken">Stops archive creation before any artifact is returned.</param>
    /// <returns>The original output directory and a validated exchange-set artifact, excluding mapper input YAML.</returns>
    /// <exception cref="ArgumentException">The request is not an S-57 candidate or its export identity is invalid.</exception>
    /// <exception cref="InvalidOperationException">The compiler did not produce the unique non-empty base cell or requested update.</exception>
    /// <exception cref="InvalidDataException">The archive contains ambiguous, mismatched or unsafe dataset members.</exception>
    /// <remarks>Only ZIP paths change. Dataset and catalogue bytes, and paths relative to an existing ENC_ROOT, remain intact.</remarks>
    internal static async Task<ExportEngineResult> ReadS57ExportResultAsync(ExportEngineRequest request, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(request);
        if (request.ProductSpecification != ProductSpecification.S57)
            throw new ArgumentException("An S-57 candidate is required.", nameof(request));
        var outputDirectory = Path.GetFullPath(ExportOutputPath.GetCandidateDirectory(request.OutputRoot, request.DatasetName, request.ProductSpecification, request.Edition, request.Update));
        var datasetDirectory = Path.GetFullPath(ExportOutputPath.GetS57DatasetFilesDirectory(request.OutputRoot, request.DatasetName, request.Edition, request.Update));
        var datasetFile = new FileInfo(Path.Combine(datasetDirectory, $"{request.DatasetName}.{request.Update:000}"));
        if (!datasetFile.Exists || datasetFile.Length == 0)
            throw new CompilerOutputException($"The S-57 compiler did not create a non-empty outgoing dataset for '{request.DatasetName}'.");

        // SevenCs accepts flat and nested output. Preserve an existing exchange-set
        // root; otherwise wrap the compiler output rather than losing auxiliary files.
        var exchangeSetDirectory = outputDirectory;
        for (DirectoryInfo? directory = new(datasetDirectory); directory is not null && !string.Equals(directory.FullName, outputDirectory, StringComparison.OrdinalIgnoreCase); directory = directory.Parent) {
            if (directory.Name.Equals("ENC_ROOT", StringComparison.OrdinalIgnoreCase)) {
                exchangeSetDirectory = directory.FullName;
                break;
            }
        }
        var stagingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            Path.Combine(outputDirectory, $"{request.DatasetName}.yaml")
        };
        if (!string.IsNullOrWhiteSpace(request.SourceDatasetName))
            stagingFiles.Add(Path.Combine(outputDirectory, $"{request.SourceDatasetName}.yaml"));
        var exchangeSet = await CreateZipAsync(exchangeSetDirectory, cancellationToken, "ENC_ROOT", stagingFiles);
        // Ready must mean the stored ZIP can pass the same strict preflight as Send.
        _ = ValidationOutgoingManifest.Read(exchangeSet, "S57", request.DatasetName, request.Update);
        return new ExportEngineResult(outputDirectory, [
            new ExportEngineArtifact(ProductArtifactKind.ExchangeSet, $"{request.DatasetName}-{request.Edition}-{request.Update:000}.zip", "application/zip", exchangeSet)
        ]);
    }

    /// <summary>Validates the compiler path and returns an absolute path while keeping technical errors in server logs.</summary>
    private string GetValidatedS100CompilerExecutablePath() {
        if (string.IsNullOrWhiteSpace(_s100CompilerExecutablePath)) {
            _logger.LogError("S100 compiler prerequisite failed because {ConfigurationKey} is blank.", S100CompilerConfiguration.ExecutablePathKey);
            throw new S100CompilerPrerequisiteException();
        }

        string fullPath;
        try {
            fullPath = Path.GetFullPath(_s100CompilerExecutablePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) {
            _logger.LogError(ex, "S100 compiler prerequisite failed because {ConfigurationKey} is not a valid path.", S100CompilerConfiguration.ExecutablePathKey);
            throw new S100CompilerPrerequisiteException();
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath)) {
            _logger.LogError("S100 compiler prerequisite failed because the configured executable is unavailable. ExecutablePath: {ExecutablePath}", fullPath);
            throw new S100CompilerPrerequisiteException();
        }

        return fullPath;
    }

    /// <summary>Starts the external compiler. Tests override this boundary without launching installed tools.</summary>
    /// <param name="startInfo">The configured compiler command and redirected streams.</param>
    /// <returns>The running compiler process.</returns>
    protected virtual Process StartCompilerProcess(ProcessStartInfo startInfo) => Process.Start(startInfo)
        ?? throw new InvalidOperationException("The configured compiler process did not start.");

    /// <summary>Preserves the safe S-101 prerequisite failure contract when process creation fails.</summary>
    private Process StartCompilerProcessSafely(ProcessStartInfo startInfo, string datasetName, bool isS100Compiler) {
        try {
            return StartCompilerProcess(startInfo);
        }
        catch (Exception ex) when (isS100Compiler) {
            _logger.LogError(ex, "Configured S100 compiler could not be started for {DatasetName}.", datasetName);
            throw new S100CompilerPrerequisiteException();
        }
    }

    /// <summary>Runs a compiler in its lease workspace and captures bounded process diagnostics.</summary>
    /// <param name="executable">The selected executable path.</param>
    /// <param name="arguments">Compiler arguments without signing credentials.</param>
    /// <param name="workingDirectory">The private compiler workspace.</param>
    /// <param name="datasetName">The dataset associated with the invocation.</param>
    /// <param name="toolOutput">The export's captured compiler diagnostics.</param>
    /// <param name="cancellationToken">Stops the compiler process tree when the lease is cancelled.</param>
    /// <param name="isS100Compiler">Whether S-101 prerequisite error mapping applies.</param>
    private async Task RunProcessAsync(string executable, string arguments, string workingDirectory, string datasetName, List<ExportToolDiagnostics.ToolOutput> toolOutput, CancellationToken cancellationToken, bool isS100Compiler = false) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(executable)) {
            if (isS100Compiler)
                throw new S100CompilerPrerequisiteException();
            throw new FileNotFoundException("The configured export compiler was not found.", executable);
        }

        ExportToolDiagnostics.LogBeforeLaunch(_logger, executable, datasetName);
        var compilerName = Path.GetFileName(executable);
        _logger.LogInformation("Export tool command. CompilerName: {CompilerName}. DatasetName: {DatasetName}. WorkingDirectory: {WorkingDirectory}. Arguments: {Arguments}.",
            compilerName, datasetName, workingDirectory, ExportToolDiagnostics.SafeText(arguments));
        var startInfo = new ProcessStartInfo {
            FileName = executable,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        // The credentials are provided through the S-101 YAML only; do not inherit them in any external tool.
        startInfo.Environment.Remove(CertificateEnvironmentVariable);
        startInfo.Environment.Remove(PrivateKeyEnvironmentVariable);

        var started = Stopwatch.GetTimestamp();
        using var process = StartCompilerProcessSafely(startInfo, datasetName, isS100Compiler);
        // Drain both redirected streams concurrently: either pipe can otherwise block the compiler.
        var standardOutput = ExportToolDiagnostics.CaptureOutputAsync(process.StandardOutput, cancellationToken);
        var standardError = ExportToolDiagnostics.CaptureOutputAsync(process.StandardError, cancellationToken);
        ExportToolDiagnostics.CapturedOutput[] output;
        try {
            await process.WaitForExitAsync(cancellationToken);
            output = await Task.WhenAll(standardOutput, standardError);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // Cancelling WaitForExitAsync does not stop the compiler. Stop its process tree before deleting the private workspace or retrying.
            try {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync(CancellationToken.None);
            try {
                var partial = await Task.WhenAll(standardOutput, standardError);
                toolOutput.Add(new(compilerName, partial[0], partial[1]));
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException) { }
            _logger.LogWarning("Export compiler stopped after cancellation. DatasetName: {DatasetName}. CompilerName: {CompilerName}. Elapsed: {Elapsed}.", datasetName, compilerName, Stopwatch.GetElapsedTime(started));
            throw;
        }

        var exitCode = process.ExitCode;
        _logger.Log(exitCode == 0 ? LogLevel.Information : LogLevel.Error,
            "Export tool exited. CompilerName: {CompilerName}. DatasetName: {DatasetName}. ExitCode: {ExitCode}. Elapsed: {Elapsed}. StdoutCharacters: {StdoutCharacters}. StderrCharacters: {StderrCharacters}.",
            compilerName, datasetName, exitCode, Stopwatch.GetElapsedTime(started), output[0].CharacterCount, output[1].CharacterCount);
        toolOutput.Add(new(compilerName, output[0], output[1]));

        if (exitCode != 0)
            throw new CompilerOutputException($"The export compiler failed for '{datasetName}' with exit code {exitCode}.");
    }

    /// <summary>Archives compiler output with portable paths and an optional canonical exchange-set root.</summary>
    /// <param name="directory">Directory whose relative layout is preserved.</param>
    /// <param name="cancellationToken">Cancels copying compiler output.</param>
    /// <param name="entryPrefix">Optional top-level exchange-set directory.</param>
    /// <param name="excludedFiles">Absolute staging-input paths that must not enter the delivery artifact.</param>
    /// <returns>ZIP bytes without changing any archived file content.</returns>
    private static async Task<byte[]> CreateZipAsync(string directory, CancellationToken cancellationToken, string? entryPrefix = null, IReadOnlySet<string>? excludedFiles = null) {
        await using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)) {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)) {
                cancellationToken.ThrowIfCancellationRequested();
                if (excludedFiles?.Contains(Path.GetFullPath(file)) == true)
                    continue;
                var relativePath = Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/');
                var entryName = entryPrefix is null ? relativePath : $"{entryPrefix}/{relativePath.Replace(Path.DirectorySeparatorChar, '/')}";
                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                await using var entryStream = entry.Open();
                await using var fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                await fileStream.CopyToAsync(entryStream, cancellationToken);
            }
        }
        return stream.ToArray();
    }

    private static void PrepareOutputDirectory(ExportEngineRequest request, string outputDirectory) {
        // A new S-101 edition and every isolated non-S-101 candidate must not reuse stale compiler output.
        if (Directory.Exists(outputDirectory) && (request.ProductSpecification != ProductSpecification.S101 || request.Update == 0))
            Directory.Delete(outputDirectory, recursive: true);
        Directory.CreateDirectory(outputDirectory);

        // Updates share their edition exchange set, so only the retried target dataset file is cleared.
        if (request.ProductSpecification == ProductSpecification.S101 && request.Update > 0) {
            var updatePath = Path.Combine(ExportOutputPath.GetS101DatasetFilesDirectory(request.OutputRoot, request.DatasetName, request.Edition, request.Update), $"{request.DatasetName}.{request.Update:000}");
            if (File.Exists(updatePath))
                File.Delete(updatePath);
        }
    }

    private static string GetCompilerDatasetName(string datasetName) => datasetName.StartsWith("101DK00", StringComparison.Ordinal) ? datasetName[7..] : datasetName;

    private static void ValidateRequest(ExportEngineRequest request) {
        if (string.IsNullOrWhiteSpace(request.DatasetName))
            throw new ArgumentException("A dataset name is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.DatasetYaml))
            throw new ArgumentException("Dataset YAML is required.", nameof(request));
        if (request.Edition < 0 || request.Update < 0)
            throw new ArgumentOutOfRangeException(nameof(request), "Edition and update numbers cannot be negative.");
    }

}

/// <summary>A completed compiler invocation rejected its input or produced unusable artifacts.</summary>
internal sealed class CompilerOutputException(string message) : InvalidOperationException(message);
