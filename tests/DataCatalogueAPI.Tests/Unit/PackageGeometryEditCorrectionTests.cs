using DataCatalague.Api.Domain;
using DataCatalague.Api.Repositories;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageGeometryEditCorrectionTests
{
    private static readonly PackageGeometrySummary Absent = new(false, 0, 0, 0, []);

    [Fact]
    public void Relative_mobile_geodatabase_is_resolved_from_the_app_base_not_the_working_directory() {
        var relative = $"{Guid.NewGuid():N}.geodatabase";
        var mobilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relative);
        var originalDirectory = Directory.GetCurrentDirectory();
        var differentDirectory = Directory.CreateTempSubdirectory("geometry-edit-cwd-");
        try {
            // The provider guard checks only the file path. Native setup is covered by the endpoint fixture.
            File.WriteAllBytes(mobilePath, Array.Empty<byte>());
            Directory.SetCurrentDirectory(differentDirectory.FullName);
            Assert.False(File.Exists(relative));
            Assert.True(PackageRepository.IsLocalGeometryEditGeodatabase(relative));
            Assert.False(PackageRepository.IsLocalGeometryEditGeodatabase("missing.geodatabase"));
            Assert.False(PackageRepository.IsLocalGeometryEditGeodatabase("database.sde"));
            Assert.False(PackageRepository.IsLocalGeometryEditGeodatabase("https://example.test/a.geodatabase"));
            Assert.False(PackageRepository.IsLocalGeometryEditGeodatabase("."));
        }
        finally {
            Directory.SetCurrentDirectory(originalDirectory);
            File.Delete(mobilePath);
            differentDirectory.Delete();
        }
    }

    [Theory]
    [InlineData("point", 1, 1, 1, false)]
    [InlineData("point", 2, 0, 3, false)]
    [InlineData("point", 2, 0, 2, true)]
    [InlineData("point", 2, null, null, true)]
    [InlineData("multipoint", 2, 1, 5, false)]
    [InlineData("multipoint", 2, 0, 5, true)]
    [InlineData("multipoint", 2, null, null, true)]
    [InlineData("other", 1, null, null, true)]
    public void History_validates_point_counts_and_preserves_unknown_legacy_values(
        string type, int features, int? parts, int? positions, bool expected) {
        var before = new PackageGeometrySummary(true, features, parts, positions, [type]);
        Assert.Equal(expected, Valid("detailedGeometry.points", "clear", before, Absent));
    }

    [Fact]
    public void History_rejects_mixed_point_part_counts_and_empty_restores() {
        var mixed = new PackageGeometrySummary(true, 3, 1, 7, ["point", "multipoint"]);
        Assert.False(Valid("detailedGeometry.points", "clear", mixed, Absent));
        Assert.False(Valid("detailedGeometry.points", "restoreOriginal", Absent, Absent));
        Assert.True(Valid("detailedGeometry.points", "restoreOriginal", mixed with { PartCount = 0 }, Absent));
    }

    [Fact]
    public void History_accepts_equal_valid_counts_and_rejects_impossible_multipart_counts() {
        var before = new PackageGeometrySummary(true, 1, 2, 10, ["polygon"]);
        Assert.True(Valid("detailedGeometry.surfaces", "replace", before, before));
        Assert.False(Valid("detailedGeometry.surfaces", "replace", before, before with { PositionCount = 7 }));
        Assert.False(Valid("detailedGeometry.surfaces", "replace", before, before with { PartCount = 0 }));
        Assert.False(Valid("detailedGeometry.surfaces", "replace", before,
            new PackageGeometrySummary(true, 1, 0, 1, ["point"])));
        Assert.True(Valid("detailedGeometry.surfaces", "restoreOriginal", before,
            new PackageGeometrySummary(true, 1, null, null, ["other"])));
    }

    private static bool Valid(string field, string mode, PackageGeometrySummary before, PackageGeometrySummary after) =>
        new PackageGeometryChange([new PackageGeometryGroupChange(field, mode, before, after)]).IsValid();
}
