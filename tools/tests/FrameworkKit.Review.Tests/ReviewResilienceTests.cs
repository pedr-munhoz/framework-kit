using System.Net;
using System.Text;
using FrameworkKit.Review.Gate;
using FrameworkKit.Review.Git;
using FrameworkKit.Review.GitHub;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Output;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Tests;

public sealed class ReviewResilienceTests : IDisposable
{
    private readonly TempRepo _repo = new();
    private readonly FakeGitHub _gh = new();
    private DateTimeOffset _now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() => _repo.Dispose();

    private PrReviewService Service(IModelClient model, TimeSpan? limit = null) =>
        new(_gh, model, new GitRepository(_repo.Root), FakeGitHub.Repo, () => _now, timeLimit: limit);

    private string Change()
    {
        _repo.Write("src/Catalogue/Books/X.cs", "class X {}\n");
        _repo.Edit("specs/catalogue/add_book.feature", "Feature: Add a book\n", "Feature: Add a book to the catalogue\n");
        var head = _repo.Commit("feat: x", "dev");
        _gh.AddPr(7, _repo.BaseSha, head);
        return head;
    }

    private sealed class Hanging : IModelClient
    {
        public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }
    }

    [Fact]
    public async Task A_hanging_model_ends_as_an_outage_within_the_time_limit()
    {
        Change();

        var outcome = await Service(new Hanging(), TimeSpan.FromMilliseconds(100)).ReviewPullRequestAsync(7, null, CancellationToken.None);

        Assert.Equal(GateState.Waiting, outcome.Decision.State);
    }

    [Fact]
    public async Task A_job_that_dies_leaves_a_record_the_retry_picks_up()
    {
        Change();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service(new ScriptedModel(_ => throw new InvalidOperationException("killed"))).ReviewPullRequestAsync(7, null, CancellationToken.None));

        Assert.Empty(await Service(new ScriptedModel(ScriptedModel.Clean)).RetryErroredAsync(CancellationToken.None));   // may still be running
        _now = _now.AddHours(1);
        var retried = await Service(new ScriptedModel(ScriptedModel.Clean)).RetryErroredAsync(CancellationToken.None);

        Assert.Equal(GateState.Passed, Assert.Single(retried).Outcome.Decision.State);
    }

    [Fact]
    public async Task A_retry_asks_only_the_prompts_that_did_not_answer_and_keeps_the_calibration_report()
    {
        var head = Change();
        _repo.Edit("policy/checks.yaml", "version: 3", "version: 4");
        head = _repo.Commit("chore: checks", "dev");
        _gh.AddPr(7, _repo.BaseSha, head);
        _gh.Checks.Add((head, "review-calibration", CheckConclusion.Success, "ok", "## the published report", ""));
        await Service(new ScriptedModel(r => ScriptedModel.PromptOf(r) == "framework"
            ? throw new ModelUnavailableException("down") : ScriptedModel.Clean(r))).ReviewPullRequestAsync(7, null, CancellationToken.None);
        var model = new ScriptedModel(ScriptedModel.Clean);

        await Service(model).RetryErroredAsync(CancellationToken.None);

        Assert.Contains("## the published report", Assert.Single(model.Requests).UserMessage);
    }

    [Fact]
    public async Task An_unreadable_answer_is_not_deferrable_and_stops_being_retried()
    {
        Change();
        var model = new ScriptedModel(_ => "not json");
        await Service(model).ReviewPullRequestAsync(7, null, CancellationToken.None);

        for (var i = 1; i < ReviewRecord.MaxUnusableRuns; i++)
        {
            _now = _now.AddHours(1);
            Assert.Single(await Service(model).RetryErroredAsync(CancellationToken.None));
        }
        _now = _now.AddHours(48);
        Assert.Empty(await Service(model).RetryErroredAsync(CancellationToken.None));

        _gh.Prs[7] = _gh.Prs[7] with { Labels = ["ai-review-deferred"] };
        _gh.Comment(7, "/defer The provider has been down for two days", at: _now);
        var d = await Service(model).ReevaluateAsync(7, CancellationToken.None);
        Assert.Equal(GateState.Waiting, d!.Decision.State);
    }

    [Fact]
    public async Task One_failing_item_does_not_stop_the_scheduled_run()
    {
        Change();
        await Service(new ScriptedModel(ScriptedModel.Clean) { Unavailable = true }).ReviewPullRequestAsync(7, null, CancellationToken.None);
        _gh.AddPr(3, _repo.BaseSha, "0000000000000000000000000000000000000000");
        _gh.Checks.Add(("0000000000000000000000000000000000000000", "ai-review", CheckConclusion.Failure, "x", "x",
            "<!-- fk:review-record -->\n```json\n{broken\n```"));
        var service = Service(new ScriptedModel(ScriptedModel.Clean));

        var retried = await service.RetryErroredAsync(CancellationToken.None);

        Assert.Equal(7, Assert.Single(retried).Number);
        Assert.StartsWith("PR #3:", Assert.Single(service.Failures));
    }

    [Theory]
    [InlineData("""{"findings":[],"findings":[]}""")]
    [InlineData("""{"findings":[{"rule":"C1","rule":"C1","severity":"blocking"}]}""")]
    public void A_repeated_key_is_invalid_output(string answer) =>
        Assert.Throws<OutputParser.InvalidOutputException>(() => OutputParser.Parse(answer, new HashSet<string> { "C1" }, "code-review@2"));

    [Fact]
    public void An_unreadable_api_reply_is_no_verdict() =>
        Assert.Throws<ModelUnavailableException>(() => AnthropicMessagesClient.ParseSuccess("<html>"));

    [Fact]
    public void A_huge_story_number_is_no_story() => Assert.Null(PrContext.StoryNumber("Story: #99999999999\n"));

    [Fact]
    public void Findings_without_a_quote_are_told_apart_by_their_explanation() =>
        Assert.NotEqual(Fingerprint.Of("F2", "policy/review.yaml", null, null, "one"), Fingerprint.Of("F2", "policy/review.yaml", null, null, "two"));

    [Fact]
    public async Task A_rule_that_cannot_be_overridden_blocks_even_when_marked_advisory()
    {
        Change();
        var model = new ScriptedModel(r => ScriptedModel.PromptOf(r) == "code"
            ? ScriptedModel.Response("code-review@2", ("G1", "advisory", "src/Catalogue/Books/X.cs", 1, "class X"))
            : ScriptedModel.Clean(r));

        var outcome = await Service(model).ReviewPullRequestAsync(7, null, CancellationToken.None);

        Assert.Equal(GateState.Blocked, outcome.Decision.State);
    }

    [Fact]
    public void A_long_record_still_reads_back_and_one_that_cannot_fit_fails()
    {
        RecordedFinding F(int i) => new($"{i:x12}", "C1", Severity.Blocking, "src/A.cs", 1, new string('e', 3000), new string('d', 3000));
        ReviewRecord Record(int findings) => new(1, "b", "h", _now, null, "test",
            [new PromptReview("code", "code-review@2", "m", ReviewStatus.Ok, null, Enumerable.Range(0, findings).Select(F).ToList(), [], [], 0, 0)]);

        Assert.Equal(40, ReviewRecord.FromCheckText(Record(40).ToCheckText())!.Reviews[0].Findings.Count);
        Assert.Throws<InvalidOperationException>(() => Record(1000).ToCheckText());
    }

    [Fact]
    public void Rejected_lines_of_one_comment_are_capped()
    {
        var gate = ReviewPolicy.Load(_repo.Root).Gate;
        var comment = new IssueComment(1, "outsider", string.Join('\n', Enumerable.Repeat("/defer a long enough justification", 2000)), _now, "u");

        Assert.Equal(6, Commands.Scan([comment], gate).Rejected.Count);
    }

    [Fact]
    public void A_misspelled_policy_key_is_refused()
    {
        _repo.Edit("policy/review.yaml", "applies_to: [\"specs/**\"", "aplies_to: [\"specs/**\"");

        Assert.Throws<PolicyException>(() => ReviewPolicy.Load(_repo.Root));
    }

    [Fact]
    public async Task The_protected_paths_come_from_the_base()
    {
        Change();
        _repo.Write("policy/protected-paths.yaml", "version: 1\nprotected: []\n");
        _gh.AddPr(7, _repo.BaseSha, _repo.Commit("chore: paths", "dev"));
        var model = new ScriptedModel(ScriptedModel.Clean);

        await Service(model).ReviewPullRequestAsync(7, null, CancellationToken.None);

        var code = model.Requests.Single(r => ScriptedModel.PromptOf(r) == "code").UserMessage;
        Assert.Contains("\"src/*/Program.cs\"", code);
        Assert.DoesNotContain("protected: []", code);
    }

    [Fact]
    public async Task A_binary_file_is_named_but_its_content_is_not_sent()
    {
        _repo.Write("src/Catalogue/logo.bin", "BINARY\0CONTENT");
        _gh.AddPr(7, _repo.BaseSha, _repo.Commit("feat: logo", "dev"));
        var model = new ScriptedModel(ScriptedModel.Clean);

        await Service(model).ReviewPullRequestAsync(7, null, CancellationToken.None);

        var request = Assert.Single(model.Requests).UserMessage;
        Assert.Contains("<file path=\"src/Catalogue/logo.bin\">", request);
        Assert.Contains("[binary file, content not shown]", request);
        Assert.DoesNotContain("CONTENT", request);
    }

    private sealed class Flaky(int failures) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(++Calls <= failures ? HttpStatusCode.BadGateway : HttpStatusCode.Created)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
    }

    [Fact]
    public async Task A_brief_server_error_is_retried()
    {
        var handler = new Flaky(2);
        var client = new GitHubRestClient(new HttpClient(handler), "dev/catalogue", "t", 42, (_, _) => Task.CompletedTask);

        await client.CreateCheckRunAsync("abc", "ai-review", CheckConclusion.Success, "t", "s", "", CancellationToken.None);

        Assert.Equal(3, handler.Calls);
    }
}
