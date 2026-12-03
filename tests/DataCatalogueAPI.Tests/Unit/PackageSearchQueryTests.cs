using DataCatalague.Api.Domain;
using DataCatalague.Api.Repositories;

namespace DataCatalogue.Api.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PackageSearchQueryTests
{
    [Fact]
    public void Query_validation_checks_raw_length_and_unicode_before_trimming() {
        var boundary = new string(' ', 198) + "⚓\U0001F6A2";
        foreach (var invalid in new[] { boundary, new string(' ', 201), "\tterm", "term\n", "\0", "\u0085", "\uD800", "\uDC00", "\uD800a" }) {
            Assert.False(PackageSearchQuery.TryNormalize(invalid, out var rejected));
            Assert.Null(rejected);
        }

        Assert.True(PackageSearchQuery.TryNormalize(new string(' ', 198) + "\U0001F6A2", out var supplementary));
        Assert.Equal("\U0001F6A2", supplementary);
        Assert.True(PackageSearchQuery.TryNormalize("\u2002A  + B\u00A0", out var normalized));
        Assert.Equal("A  + B", normalized);
        Assert.True(PackageSearchQuery.TryNormalize(new string(' ', 200), out var browse));
        Assert.Equal("", browse);
    }

    [Fact]
    public void Canonical_identity_is_exact_and_missing_metadata_does_not_match() {
        Assert.True(PackageSearchQuery.Matches("abc", null, "abc"));
        Assert.False(PackageSearchQuery.Matches("abc", null, "ABC"));
        Assert.False(PackageSearchQuery.Matches("abc", null, "ab"));
        Assert.False(PackageSearchQuery.Matches("abc", new("", "excluded", null, "", null, null), "excluded"));
    }

    [Theory]
    [InlineData("æ", true)]
    [InlineData("ø", true)]
    [InlineData("å", true)]
    [InlineData("a\u030A", false)]
    [InlineData("oe", false)]
    [InlineData("o", false)]
    public void Literal_ordinal_matching_checks_Danish_case_pairs(string query, bool expected) {
        Assert.Equal(expected, PackageSearchQuery.Matches("id", new(null, null, "Æ Ø Å", null, null, null), query));
        Assert.Equal(expected, PackageSearchQuery.Matches("id", new(null, null, "æ ø å", null, null, null), query.ToUpperInvariant()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Cancellation_stops_broad_search_without_returning_a_partial_page(int cancelAfter) {
        using var cancellation = new CancellationTokenSource();
        var enumerated = 0;
        if (cancelAfter == 0) { cancellation.Cancel(); }

        var error = Assert.Throws<OperationCanceledException>(() => {
            _ = PackageRepository.SelectPage(Candidates(), new PipelineAssignmentIndex(), category: null, page: 1, pageSize: 1,
                hasPipeline: null, pipelineId: null, assignmentStatus: null, query: "match", cancellationToken: cancellation.Token);
        });
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(cancelAfter, enumerated);

        IEnumerable<KeyValuePair<string, PackageState>> Candidates() {
            for (var index = 0; index < 20; index++) {
                enumerated++;
                if (enumerated == cancelAfter) { cancellation.Cancel(); }
                var id = $"id-{index}";
                yield return new(id, new PackageState { Id = new(id), MetaData = new(null, null, "Broad match", null, null, null) });
            }
        }
    }
}
