using ProductCatalogue.Shared.Logging;
using Serilog;

namespace ProductCatalogue.Scheduler.Tests;

/// <summary>Exercises the shared file configuration using isolated development log directories.</summary>
public sealed class DeveloperLogTests
{
    /// <summary>Two independent loggers append to the same rolling files and identify their originating application.</summary>
    [Fact]
    public async Task ApiAndSchedulerShareTheSameFile() {
        var root = Path.Combine(Path.GetTempPath(), $"pc-developer-log-{Guid.NewGuid():N}");
        try {
            using (var api = DeveloperLog.Configure(new LoggerConfiguration(), true, "API", root).CreateLogger())
            using (var scheduler = DeveloperLog.Configure(new LoggerConfiguration(), true, "Scheduler", root).CreateLogger()) {
                await Task.WhenAll(Task.Run(() => {
                    for (var i = 0; i < 10; i++)
                        api.Information("API test event {Index}", i);
                }), Task.Run(() => {
                    for (var i = 0; i < 10; i++)
                        scheduler.Information("Scheduler test event {Index}", i);
                }));
            }
            var directory = Path.GetDirectoryName(DeveloperLog.GetPath(root))!;
            var lines = Directory.GetFiles(directory, "Developer-*.log").SelectMany(File.ReadLines).ToArray();
            Assert.Equal(10, lines.Count(line => line.Contains("[API]", StringComparison.Ordinal) && line.Contains("API test event", StringComparison.Ordinal)));
            Assert.Equal(10, lines.Count(line => line.Contains("[Scheduler]", StringComparison.Ordinal) && line.Contains("Scheduler test event", StringComparison.Ordinal)));
        }
        finally {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Production does not create or append to the development file.</summary>
    [Fact]
    public void ProductionDoesNotCreateDevelopmentLog() {
        var root = Path.Combine(Path.GetTempPath(), $"pc-developer-log-{Guid.NewGuid():N}");
        try {
            using (var logger = DeveloperLog.Configure(new LoggerConfiguration(), false, "Scheduler", root).CreateLogger())
                logger.Information("Production event");
            Assert.False(Directory.Exists(root));
        }
        finally {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
