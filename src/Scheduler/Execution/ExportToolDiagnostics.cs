using System.Text;
using System.Text.RegularExpressions;

namespace ProductCatalogue.Scheduler.Execution;

/// <summary>Reports the actual executable selected for each launch without imposing version or age requirements.</summary>
internal static class ExportToolDiagnostics
{
    // Limit console volume without stopping the pipe reader or hiding the final compiler error.
    /// <summary>Maximum retained characters per compiler stream before truncation markers.</summary>
    internal const int MaximumOutputCharacters = 16_384;
    /// <summary>Maximum displayed characters per failed compiler stream, including its truncation marker.</summary>
    internal const int MaximumLoggedOutputCharacters = 2_048;
    private const int MaximumInventoryFiles = 100;
    private static readonly Regex SensitiveText = new(@"(?i)\b(?:password|passwd|pwd|username|user\s*id|client[_ -]?secret|secret|private[_ -]?key|certificate|access[_ -]?token|refresh[_ -]?token|api[_ -]?key|authorization|connection\s*string|java_tool_options)\s*[:=]|\bbearer\s+|://[^\s/@]+@|-----BEGIN [^-\r\n]*PRIVATE KEY-----", RegexOptions.CultureInvariant);

    /// <summary>Captures the bounded tail and original character count of a redirected process stream.</summary>
    /// <param name="Text">Bounded, filtered diagnostic text.</param>
    /// <param name="CharacterCount">Number of characters drained before filtering or truncation.</param>
    internal readonly record struct CapturedOutput(string Text, long CharacterCount);

    /// <summary>Drains a redirected stream completely while retaining only a bounded diagnostic tail.</summary>
    /// <param name="reader">The redirected compiler output or error stream.</param>
    /// <param name="cancellationToken">Stops the read when the execution is cancelled.</param>
    /// <returns>Sanitized output and the original character count.</returns>
    internal static async Task<CapturedOutput> CaptureOutputAsync(TextReader reader, CancellationToken cancellationToken) {
        var buffer = new char[4096];
        var line = new StringBuilder();
        var tail = new Queue<string>();
        var tailLength = 0;
        long characterCount = 0;
        var truncated = false;
        var overlong = false;
        var inPrivateKey = false;

        void FinishLine(bool newline) {
            var value = line.ToString();
            if (value.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase) && value.Contains("-----BEGIN", StringComparison.OrdinalIgnoreCase))
                inPrivateKey = true;
            var safe = inPrivateKey ? "[diagnostic suppressed: possible credentials]" :
                overlong ? "[overlong diagnostic line omitted]" : SafeText(value);
            if (inPrivateKey && value.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase) && value.Contains("-----END", StringComparison.OrdinalIgnoreCase))
                inPrivateKey = false;
            if (overlong)
                truncated = true;
            if (newline)
                safe += "\n";
            tail.Enqueue(safe);
            tailLength += safe.Length;
            while (tailLength > MaximumOutputCharacters && tail.TryDequeue(out var removed)) {
                tailLength -= removed.Length;
                truncated = true;
            }
            line.Clear();
            overlong = false;
        }

        try {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0) {
                characterCount += read;
                for (var i = 0; i < read; i++) {
                    var ch = buffer[i];
                    if (ch == '\n')
                        FinishLine(newline: true);
                    else if (line.Length < MaximumOutputCharacters)
                        line.Append(ch);
                    else
                        overlong = true;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // Return the diagnostics already read; the process runner still owns cancellation and termination.
        }
        if (line.Length > 0 || overlong)
            FinishLine(newline: false);
        return new((truncated ? "[truncated]\n" : string.Empty) + string.Concat(tail), characterCount);
    }

    /// <summary>Bounded output from one tool, retained until the complete export succeeds or fails.</summary>
    /// <param name="CompilerName">Executable file name.</param>
    /// <param name="Stdout">Filtered standard output.</param>
    /// <param name="Stderr">Filtered standard error.</param>
    internal readonly record struct ToolOutput(string CompilerName, CapturedOutput Stdout, CapturedOutput Stderr);

    /// <summary>Logs captured streams only when the export fails, including failures after a zero exit code.</summary>
    /// <param name="logger">Local Scheduler logger.</param>
    /// <param name="datasetName">Dataset being exported.</param>
    /// <param name="tools">Captured tool invocations belonging to this export attempt.</param>
    internal static void LogFailedTools(ILogger logger, string datasetName, IEnumerable<ToolOutput> tools) {
        foreach (var tool in tools) {
            LogOutput(logger, tool.CompilerName, datasetName, "stdout", tool.Stdout, LogLevel.Error);
            LogOutput(logger, tool.CompilerName, datasetName, "stderr", tool.Stderr, LogLevel.Error);
        }
    }

    /// <summary>Suppresses diagnostics with common credential markers and bounds other diagnostic text.</summary>
    /// <remarks>This is a defensive filter, not a guarantee against arbitrary sensitive compiler output.</remarks>
    /// <param name="text">Local tool diagnostics, never connection settings or source YAML.</param>
    /// <returns>Bounded text or a suppression marker.</returns>
    internal static string SafeText(string text) {
        if (SensitiveText.IsMatch(text))
            return "[diagnostic suppressed: possible credentials]";
        // Escape terminal control characters while preserving diagnostic line breaks and tabs.
        var clean = new string(text.Select(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t') ? '?' : ch).ToArray());
        return clean.Length > MaximumOutputCharacters ? clean[..MaximumOutputCharacters] + " [truncated]" : clean;
    }

    /// <summary>Reports a short tail of a non-empty captured stream when the enclosing export has failed.</summary>
    /// <param name="logger">Local Scheduler logger.</param>
    /// <param name="compilerName">Executable file name.</param>
    /// <param name="datasetName">Dataset associated with this invocation.</param>
    /// <param name="streamName">The stdout or stderr stream label.</param>
    /// <param name="output">Previously captured and filtered output.</param>
    /// <param name="level">Severity assigned to the failed export diagnostics.</param>
    internal static void LogOutput(ILogger logger, string compilerName, string datasetName, string streamName, CapturedOutput output, LogLevel level) {
        if (string.IsNullOrWhiteSpace(output.Text))
            return;

        // The failure is often at the end of the stream. Bound only the displayed text so
        // pipe draining and credential filtering remain independent of the logging limit.
        const string truncationMarker = "[truncated]\n";
        var text = output.Text.Length > MaximumLoggedOutputCharacters
            ? truncationMarker + output.Text[^(MaximumLoggedOutputCharacters - truncationMarker.Length)..]
            : output.Text;

        logger.Log(level, "Export tool {StreamName}. CompilerName: {CompilerName}. DatasetName: {DatasetName}. Output: {CompilerOutput}",
            streamName, compilerName, datasetName, text);
    }

    /// <summary>Logs local compiler failures and inventories generated files for a retained workspace.</summary>
    /// <remarks>Only file names and sizes are inspected, not source YAML or generated file contents.</remarks>
    /// <param name="logger">Local Scheduler logger.</param>
    /// <param name="exception">Original compiler or output verification exception.</param>
    /// <param name="outputDirectory">Private candidate workspace to inspect.</param>
    /// <param name="datasetName">Dataset being exported.</param>
    internal static void LogFailure(ILogger logger, Exception exception, string outputDirectory, string datasetName) {
        logger.LogError("Export tool or output verification failed. DatasetName: {DatasetName}. OutputDirectory: {OutputDirectory}. FailureType: {FailureType}. ExceptionMessage: {ExceptionMessage}. StackTrace: {StackTrace}.",
            datasetName, outputDirectory, exception.GetType().Name, SafeText(exception.Message), exception.StackTrace);
        try {
            var files = new List<string>();
            if (Directory.Exists(outputDirectory)) {
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
                foreach (var file in Directory.EnumerateFiles(outputDirectory, "*", options).Take(MaximumInventoryFiles + 1))
                    files.Add($"{Path.GetRelativePath(outputDirectory, file)} ({new FileInfo(file).Length} bytes)");
            }
            var truncated = files.Count > MaximumInventoryFiles;
            logger.LogWarning("Export output inventory at failure. DatasetName: {DatasetName}. OutputDirectory: {OutputDirectory}. FilesListed: {FilesListed}. Truncated: {Truncated}. Files: {GeneratedFiles}",
                datasetName, outputDirectory, Math.Min(files.Count, MaximumInventoryFiles), truncated, SafeText(string.Join("\n", files.Take(MaximumInventoryFiles))));
        }
        catch (Exception inventoryError) when (inventoryError is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            // Diagnostics must not replace the original compiler exception or prevent receipt submission.
            logger.LogWarning("Export output inventory unavailable. DatasetName: {DatasetName}. FailureType: {FailureType}. Diagnostic: {Diagnostic}.",
                datasetName, inventoryError.GetType().Name, SafeText(inventoryError.Message));
        }
    }

    /// <summary>Logs inherited Java-option availability and executable modification time immediately before launch.</summary>
    /// <param name="logger">The export engine logger carrying its source context.</param>
    /// <param name="executable">The existing executable selected for this invocation.</param>
    /// <param name="datasetName">The export dataset associated with the process.</param>
    internal static void LogBeforeLaunch(ILogger logger, string executable, string datasetName) {
        WarnIfJavaOptionsMissing(logger, Environment.GetEnvironmentVariable("JAVA_TOOL_OPTIONS"), datasetName);
        try {
            var file = new FileInfo(executable);
            logger.LogInformation("Starting export tool. CompilerName: {CompilerName}. ExecutablePath: {ExecutablePath}. LastModifiedUtc: {LastModifiedUtc:O}. DatasetName: {DatasetName}.",
                file.Name, file.FullName, file.LastWriteTimeUtc, datasetName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            // File metadata is diagnostic only; failure to read it must not decide whether the tool runs.
            logger.LogWarning(exception, "Export tool modification time could not be read. ExecutablePath: {ExecutablePath}. DatasetName: {DatasetName}.", executable, datasetName);
        }
    }

    /// <summary>Warns when the process has no Java options without disclosing the variable's contents.</summary>
    /// <param name="logger">The export engine logger.</param>
    /// <param name="javaOptions">The value inherited by the current process; never logged.</param>
    /// <param name="datasetName">The export being prepared.</param>
    internal static void WarnIfJavaOptionsMissing(ILogger logger, string? javaOptions, string datasetName) {
        if (string.IsNullOrWhiteSpace(javaOptions))
            logger.LogWarning("JAVA_TOOL_OPTIONS is not set in this process. DatasetName: {DatasetName}.", datasetName);
    }
}
