using System.Text.Json;
using DataCatalague.Api.Domain;

namespace DataCatalogue.Api.Tests.Unit;

public sealed class WorkspaceLockTests
{
    [Theory]
    [InlineData(@"prod\B012345", "b012345")]
    [InlineData(@"OTHER\B012345", null)]
    [InlineData("B012345", null)]
    [InlineData(@"PROD\alice", null)]
    [InlineData(@"PROD\B１２３", null)]
    [InlineData(@"PROD\B1234567890123456", null)]
    public void Identity_mapping_is_domain_scoped_and_preserves_leading_zeroes(string name, string? expected) =>
        Assert.Equal(expected, WorkspaceAccount.FromPrincipalName(name));

    [Fact]
    public void Claim_accepts_unconditional_retry_and_requires_the_observed_owner_to_take_over_conditionally() {
        var unconditional = WorkspaceLockExpectation.Parse(default);
        using var unlocked = JsonDocument.Parse("""{"expectedOwner":null}""");
        using var assigned = JsonDocument.Parse("""{"expectedOwner":"B012345"}""");
        var expectUnlocked = WorkspaceLockExpectation.Parse(unlocked.RootElement);
        var expectAssigned = WorkspaceLockExpectation.Parse(assigned.RootElement);
        Assert.Equal("b100001", unconditional.Resolve("b012345", "b100001", true));
        Assert.Equal("b100001", expectUnlocked.Resolve(null, "b100001", true));
        Assert.Equal("b100001", expectUnlocked.Resolve("b100001", "b100001", true));
        Assert.Throws<WorkspaceConflictException>(() => expectUnlocked.Resolve("b012345", "b100001", true));
        Assert.Equal("b100001", expectAssigned.Resolve("b012345", "b100001", true));
        Assert.Throws<WorkspaceConflictException>(() => expectAssigned.Resolve("b100002", "b100001", true));
    }

    [Fact]
    public void Release_checks_current_owner_and_is_idempotent_for_confirmed_unlocked_state() {
        var release = default(WorkspaceLockExpectation);
        Assert.Null(release.Resolve("b100001", "b100001", false));
        Assert.Null(release.Resolve(null, "b100001", false));
        Assert.Throws<WorkspaceConflictException>(() => release.Resolve("b100002", "b100001", false));
    }
}
