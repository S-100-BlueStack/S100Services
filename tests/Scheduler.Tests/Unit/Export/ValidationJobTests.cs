using System.IO.Compression;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogue.Scheduler.Execution;
using ProductCatalogue.Scheduler.Jobs;

namespace TestProductCatalogueAPI.Unit.Export;

/// <summary>Checks lease-local input restoration without contacting the validation provider.</summary>
public sealed class ValidationJobTests
{
    /// <summary>Restores only the exact reserved S-101 cell.</summary>
    [Theory]
    [InlineData("S101", "101DK0041335E", "S100_ROOT/S-101/DATASET_FILES/101DK0041335E.000")]
    public async Task RestoresExactBaseCell(string specification, string datasetName, string archivePath) {
        var root = Path.Combine(Path.GetTempPath(), $"pc-validation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try {
            var input = Path.Combine(root, "exchange-set.zip");
            using (var zip = ZipFile.Open(input, ZipArchiveMode.Create)) {
                using var content = zip.CreateEntry(archivePath).Open();
                content.Write("base cell"u8);
            }
            var plan = new EncMemberPlan(Guid.NewGuid(), "101DK0041335E", datasetName, specification, Guid.NewGuid(), 1, 0, 2, 0, Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid());
            await ValidationJob.RestoreValidationDatasetAsync(plan, root, input, default);
            var target = ExportOutputPath.GetS101DatasetFilesDirectory(root, datasetName, 2, 0);
            Assert.Equal("base cell"u8.ToArray(), await File.ReadAllBytesAsync(Path.Combine(target, datasetName + ".000")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>Rejects missing, duplicate and unsafe S-101 cell entries instead of validating an arbitrary file.</summary>
    [Theory]
    [InlineData("OTHER/101DK0041335E.000", null)]
    [InlineData("S100_ROOT/S-101/DATASET_FILES/../101DK0041335E.000", null)]
    [InlineData("S100_ROOT/S-101/DATASET_FILES/101DK0041335E.000", "S100_ROOT/S-101/DATASET_FILES/101DK0041335E.000")]
    public async Task RejectsInvalidS101Input(string first, string? second) {
        var root = Path.Combine(Path.GetTempPath(), $"pc-validation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try {
            var input = Path.Combine(root, "exchange-set.zip");
            using (var zip = ZipFile.Open(input, ZipArchiveMode.Create)) {
                foreach (var path in new[] { first, second }.OfType<string>()) {
                    using var content = zip.CreateEntry(path).Open();
                    content.Write("base cell"u8);
                }
            }
            var plan = new EncMemberPlan(Guid.NewGuid(), "101DK0041335E", "101DK0041335E", "S101", Guid.NewGuid(), 1, 0, 2, 0, Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid());
            await Assert.ThrowsAsync<InvalidDataException>(() => ValidationJob.RestoreValidationDatasetAsync(plan, root, input, default));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    /// <summary>Rejects S-57 before restoring or opening an exchange set.</summary>
    [Fact]
    public async Task RejectsS57Validation() {
        var plan = new EncMemberPlan(Guid.NewGuid(), "101DK0041335E", "DK41335E", "S57", Guid.NewGuid(), 1, 0, 2, 0, Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidDataException>(() => ValidationJob.RestoreValidationDatasetAsync(plan, "unused", "unused", default));
    }
}
