using System.Net;
using System.Net.Http.Json;
using ProductCatalogue.Contracts;
using ProductCatalogue.Scheduler;
using ProductCatalogue.Scheduler.Jobs;
using ProductCatalogueAPI.Services.ValidationEmail;

namespace TestProductCatalogueAPI.Unit.Background;

/// <summary>Exercises the Scheduler's provider and API boundaries without Graph or SQL.</summary>
public sealed class ValidationMailboxExecutorTests
{
    /// <summary>Declares exact IDs, forwards relevant evidence and trims unrelated correspondence before committing the cursor.</summary>
    [Fact]
    public async Task SchedulerReadsAndAccountsForEveryPageMessage() {
        var settings = new ValidationEmailOptions { Mode = ValidationEmailMode.Live };
        var lease = new JobLease(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.PollValidationMailbox, lease, TimeSpan.FromMinutes(2), 1, null);
        var plan = new MailboxExecutionPlan(true, settings.ExecutionStamp(), DateTimeOffset.UtcNow, "old");
        using var api = new MailboxApi(plan);
        using var http = new HttpClient(api) { BaseAddress = new Uri("https://productcatalogue.invalid/") };
        var mailbox = new FakeMailbox();
        var executor = new ValidationMailboxExecutor(new ProductCatalogueClient(http), mailbox, settings, new TestParser(), TimeProvider.System);

        var receipt = await executor.RunAsync(job, default);

        Assert.Equal(ScheduledJobState.Succeeded, receipt?.State);
        Assert.Equal(["plan", "pages", "messages", "messages", "commit-page", "finish"], api.Paths);
        Assert.Equal(["ABC", "abc"], mailbox.ReadIds);
        Assert.Equal(lease, api.Declaration!.Lease);
        Assert.Equal(["ABC", "abc"], api.Declaration.MessageIds);
        Assert.Equal("old", api.Declaration.ExpectedCursor);
        Assert.Equal("next", api.Declaration.NextCursor);
        Assert.Equal("provider body", api.Evidence[0].Message.Body);
        Assert.Equal("", api.Evidence[1].Message.Body);
        Assert.False(api.Evidence[1].Message.TrustedSender);
        Assert.All(api.Evidence, evidence => Assert.Equal(api.Declaration.PageId, evidence.PageId));
    }

    /// <summary>The designated provider identity and trust configuration must match the one expected by the API.</summary>
    [Fact]
    public async Task WrongMailboxPolicyCannotStartProviderRetrieval() {
        var settings = new ValidationEmailOptions { Mode = ValidationEmailMode.Live };
        var lease = new JobLease(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var job = new ClaimedJob(Guid.NewGuid(), ScheduledJobType.PollValidationMailbox, lease, TimeSpan.FromMinutes(2), 1, null);
        using var api = new MailboxApi(new(true, "wrong", DateTimeOffset.UtcNow, null));
        using var http = new HttpClient(api) { BaseAddress = new Uri("https://productcatalogue.invalid/") };
        var mailbox = new FakeMailbox();
        var executor = new ValidationMailboxExecutor(new ProductCatalogueClient(http), mailbox, settings, new TestParser(), TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.RunAsync(job, default));

        Assert.Equal(["plan"], api.Paths);
        Assert.Empty(mailbox.ReadIds);
    }

    private sealed class MailboxApi(MailboxExecutionPlan plan) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public BeginMailboxPage? Declaration { get; private set; }
        public List<RecordMailboxEvidence> Evidence { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            var action = request.RequestUri!.Segments[^1];
            Paths.Add(action);
            if (action == "plan")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(plan) };
            if (action == "finish")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new JobReceipt(ScheduledJobState.Succeeded)) };
            if (action == "pages")
                Declaration = await request.Content!.ReadFromJsonAsync<BeginMailboxPage>(token);
            if (action == "messages")
                Evidence.Add((await request.Content!.ReadFromJsonAsync<RecordMailboxEvidence>(token))!);
            return new(HttpStatusCode.NoContent);
        }
    }

    private sealed class FakeMailbox : IValidationMailbox
    {
        public List<string> ReadIds { get; } = [];
        public Task<ValidationMailboxPage> ReadPageAsync(string? cursor, DateTimeOffset initialFrom, CancellationToken token) =>
            Task.FromResult(new ValidationMailboxPage(["ABC", "abc"], "next", true));

        public Task<ValidationEmailMessage> ReadMessageAsync(string id, CancellationToken token) {
            ReadIds.Add(id);
            return Task.FromResult(new ValidationEmailMessage(id, null, "provider@example.invalid", DateTimeOffset.UtcNow,
                id == "ABC" ? "Relevant" : "Unrelated", "provider body", [], true));
        }
    }

    private sealed class TestParser : IValidationEmailParser
    {
        public string ProviderName => "Test";
        public ValidationEmailParseResult Parse(ValidationEmailMessage message) => throw new NotSupportedException();
        public bool IsRelevantSubject(string subject) => subject == "Relevant";
        public bool IsRelevantAttachment(string name) => false;
    }
}
