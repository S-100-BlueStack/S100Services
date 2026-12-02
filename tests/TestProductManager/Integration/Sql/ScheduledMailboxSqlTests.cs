using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace TestProductCatalogueAPI.Integration.Sql;

/// <summary>Exercises cursor ownership and durable mailbox accounting without contacting Graph.</summary>
public sealed class ScheduledMailboxSqlTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string OtherSid = "S-1-5-21-1-2-3-1002";
    private static readonly ValidationEmailOptions Settings = new() {
        Mode = ValidationEmailMode.Live, TenantId = "8f37558d-5243-4f2e-ad4a-9a707c4bf718",
        Mailbox = "test@example.invalid", AllowedSenders = ["sender@example.invalid"]
    };

    /// <summary>A page is not committed until all declared identities are accounted for. Result and page replay are safe.</summary>
    [DpcSqlFact]
    public async Task PageCommitRequiresEveryMessageAndReplays() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        Assert.Null(await queue.ClaimAsync(Request(), OtherSid, default));
        Assert.Null(await queue.PrepareMailboxAsync(job.JobId, job.Lease, OtherSid, Settings, default));
        var plan = Assert.IsType<MailboxExecutionPlan>(await queue.PrepareMailboxAsync(job.JobId, job.Lease, Sid, Settings, default));
        Assert.True(plan.ReadGraph);
        Assert.Null(await queue.PrepareMailboxAsync(job.JobId, job.Lease, Sid, new() { Mode = ValidationEmailMode.Simulation }, default));
        Assert.Equal(plan, await queue.PrepareMailboxAsync(job.JobId, job.Lease, Sid, Settings, default));

        var declaration = new BeginMailboxPage(job.Lease, Guid.NewGuid(), plan.Cursor, Link("delta"), true, false, ["ABC", "abc"]);
        Assert.True(await queue.BeginMailboxPageAsync(job.JobId, declaration, Sid, plan.ConfigurationStamp, default));
        Assert.True(await queue.BeginMailboxPageAsync(job.JobId, declaration, Sid, plan.ConfigurationStamp, default));
        Assert.False(await queue.BeginMailboxPageAsync(job.JobId, declaration with { NextCursor = Link("changed") }, Sid, plan.ConfigurationStamp, default));
        Assert.False(await queue.RecordMailboxEvidenceAsync(job.JobId, job.Lease, declaration.PageId, Message("notdeclared"), true, Sid, plan.ConfigurationStamp, default));
        Assert.False(await queue.RecordMailboxEvidenceAsync(job.JobId, job.Lease, declaration.PageId, Message("ABC"), true, OtherSid, plan.ConfigurationStamp, default));
        Assert.True(await queue.RecordMailboxEvidenceAsync(job.JobId, job.Lease, declaration.PageId, Message("ABC"), true, Sid, plan.ConfigurationStamp, default));

        var commit = new CommitMailboxPage(job.Lease, declaration.PageId);
        Assert.False(await queue.CommitMailboxPageAsync(job.JobId, commit, Sid, Settings, default));
        Assert.Null(await queue.CompleteMailboxAsync(job.JobId, job.Lease, Sid, plan.ConfigurationStamp, default));
        Assert.Null(await db.QueryAsync<string?>("SELECT cursor_url FROM dbo.IcEncMailboxSync;"));
        Assert.True(await queue.RecordMailboxEvidenceAsync(job.JobId, job.Lease, declaration.PageId, Message("abc"), false, Sid, plan.ConfigurationStamp, default));
        Assert.True(await queue.CommitMailboxPageAsync(job.JobId, commit, Sid, Settings, default));
        Assert.True(await queue.CommitMailboxPageAsync(job.JobId, commit, Sid, Settings, default));
        Assert.Equal(Link("delta"), await db.QueryAsync<string>("SELECT cursor_url FROM dbo.IcEncMailboxSync;"));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.IcEncInboundEmail;"));

        var receipt = await queue.CompleteMailboxAsync(job.JobId, job.Lease, Sid, plan.ConfigurationStamp, default);
        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(receipt, await queue.CompleteMailboxAsync(job.JobId, job.Lease, Sid, plan.ConfigurationStamp, default));
        Assert.Equal(1, await db.QueryAsync<int>("""
            SELECT COUNT(*) FROM dbo.ScheduledJobAttempt WHERE lease_id = @LeaseId
                AND execution_context IS NOT NULL AND received_at_utc IS NOT NULL AND result_sha256 IS NULL;
            """, job.Lease));

        await db.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "DpcMigrations", "Clear-All-Tables.sql")));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.IcEncMailboxPageMessage;"));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.IcEncMailboxPage;"));
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.ScheduledJobAttempt;"));
    }

    /// <summary>After an interrupted page a new lease resumes the same cursor and reuses immutable persisted evidence.</summary>
    [DpcSqlFact]
    public async Task ExpiredPageCanBeReplayedAndResetPreservesInitialBoundary() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        var initial = Assert.IsType<MailboxExecutionPlan>(await queue.PrepareMailboxAsync(job.JobId, job.Lease, Sid, Settings, default));
        var page = new BeginMailboxPage(job.Lease, Guid.NewGuid(), initial.Cursor, Link("partial"), false, false, ["ABC"]);
        Assert.True(await queue.BeginMailboxPageAsync(job.JobId, page, Sid, initial.ConfigurationStamp, default));
        Assert.True(await queue.RecordMailboxEvidenceAsync(job.JobId, job.Lease, page.PageId, Message("ABC"), true, Sid, initial.ConfigurationStamp, default));
        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob SET lease_expires_at_utc = DATEADD(second, -1, TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
            WHERE job_id = @JobId;
            """, job);
        Assert.Null(await queue.ClaimAsync(Request(), OtherSid, default));
        await db.ExecuteAsync("""
            UPDATE dbo.ScheduledJob SET available_at_utc = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00') WHERE job_id = @JobId;
            """, job);

        var retry = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), OtherSid, default));
        Assert.Equal(job.JobId, retry.JobId);
        Assert.False(await queue.CommitMailboxPageAsync(job.JobId, new(job.Lease, page.PageId), Sid, Settings, default));
        var replay = Assert.IsType<MailboxExecutionPlan>(await queue.PrepareMailboxAsync(retry.JobId, retry.Lease, OtherSid, Settings, default));
        Assert.Equal(initial.InitialFromUtc, replay.InitialFromUtc);
        Assert.Equal(initial.Cursor, replay.Cursor);
        var page2 = page with { Lease = retry.Lease, PageId = Guid.NewGuid() };
        Assert.True(await queue.BeginMailboxPageAsync(retry.JobId, page2, OtherSid, replay.ConfigurationStamp, default));
        Assert.True(await queue.RecordMailboxEvidenceAsync(retry.JobId, retry.Lease, page2.PageId, Message("ABC"), true, OtherSid, replay.ConfigurationStamp, default));
        Assert.True(await queue.CommitMailboxPageAsync(retry.JobId, new(retry.Lease, page2.PageId), OtherSid, Settings, default));
        var reset = new BeginMailboxPage(retry.Lease, Guid.NewGuid(), Link("partial"), null, true, true, []);
        Assert.True(await queue.BeginMailboxPageAsync(retry.JobId, reset, OtherSid, replay.ConfigurationStamp, default));
        Assert.True(await queue.CommitMailboxPageAsync(retry.JobId, new(retry.Lease, reset.PageId), OtherSid, Settings, default));
        Assert.Null(await db.QueryAsync<string?>("SELECT cursor_url FROM dbo.IcEncMailboxSync;"));
        Assert.Equal(initial.InitialFromUtc, await db.QueryAsync<DateTimeOffset>("SELECT initial_from_utc FROM dbo.IcEncMailboxSync;"));
        Assert.Equal(1, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.IcEncInboundEmail;"));
    }

    /// <summary>Simulation retries do not create or poll a live provider cursor.</summary>
    [DpcSqlFact]
    public async Task SimulationReceivesRetryOnlyPlan() {
        await using var db = await DpcSqlDatabase.CreateAsync();
        var queue = db.CreateScheduledJobs();
        var job = Assert.IsType<ClaimedJob>(await queue.ClaimAsync(Request(), Sid, default));
        var simulation = new ValidationEmailOptions { Mode = ValidationEmailMode.Simulation };
        var plan = Assert.IsType<MailboxExecutionPlan>(await queue.PrepareMailboxAsync(job.JobId, job.Lease, Sid, simulation, default));
        Assert.False(plan.ReadGraph);
        Assert.Equal(ScheduledJobState.Succeeded,
            (await queue.CompleteMailboxAsync(job.JobId, job.Lease, Sid, plan.ConfigurationStamp, default))?.State);
        Assert.Equal(0, await db.QueryAsync<int>("SELECT COUNT(*) FROM dbo.IcEncMailboxSync;"));
    }

    private static ClaimJobRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), ScheduledJobType.PollValidationMailbox);
    private static string Link(string cursor) => $"https://graph.microsoft.com/v1.0/users/test%40example.invalid/mailFolders/inbox/messages/delta?token={cursor}";
    private static ValidationEmailMessage Message(string id) =>
        new(id, null, "sender@example.invalid", DateTimeOffset.UtcNow, "Test report", "test body", [], true);
}
