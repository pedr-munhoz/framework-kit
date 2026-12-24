using System.Text.Json.Nodes;
using FrameworkKit.Cli;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Tests;

/// <summary>`fk review-event`: which action each GitHub event leads to.</summary>
public class ReviewEventTests : IDisposable
{
    private readonly TempRepo _repo = new();
    private readonly FakeGitHub _gh = new();
    private readonly string _eventFile = Path.GetTempFileName();

    public ReviewEventTests()
    {
        _gh.Issues[12] = new IssueInfo(12, "Add a book", "maps/CAT-12.md");
        _repo.Write("src/Catalogue/Books/X.cs", "class X {}\n");
        _gh.AddPr(7, _repo.BaseSha, _repo.Commit("feat: x", "dev"));
    }

    public void Dispose()
    {
        _repo.Dispose();
        File.Delete(_eventFile);
    }

    private async Task<(int Exit, ScriptedModel Model)> Run(string eventName, JsonObject payload)
    {
        File.WriteAllText(_eventFile, payload.ToJsonString());
        // On GitHub the comment already exists when its event fires; mirror that in the fake.
        if (eventName == "issue_comment" && payload["issue"]?["pull_request"] is not null)
            _gh.Comment(7, payload["comment"]!["body"]!.GetValue<string>(), payload["comment"]!["user"]!["login"]!.GetValue<string>());
        var model = new ScriptedModel(ScriptedModel.Clean);
        var options = new ReviewCommands.Options(eventName, _eventFile, _repo.Root, FakeGitHub.Repo, null, null, null, true);
        var exit = await ReviewCommands.RunAsync(options, _gh, model, () => DateTimeOffset.UtcNow, CancellationToken.None);
        return (exit, model);
    }

    /// <summary>Verdicts published under a name; the in-progress mark at the start of a review is not one.</summary>
    private int ChecksNamed(string name) =>
        _gh.Checks.Count(c => c.Name == name && c.Title != "AI review in progress");

    private static JsonObject PrEvent(string action) =>
        new() { ["action"] = action, ["pull_request"] = new JsonObject { ["number"] = 7 } };

    private static JsonObject CommentEvent(string body, string by = "dev", bool onPr = true)
    {
        var issue = new JsonObject { ["number"] = 7 };
        if (onPr) issue["pull_request"] = new JsonObject { ["url"] = "x" };
        return new JsonObject
        {
            ["action"] = "created",
            ["issue"] = issue,
            ["comment"] = new JsonObject { ["body"] = body, ["user"] = new JsonObject { ["login"] = by } },
        };
    }

    [Theory]
    [InlineData("opened")]
    [InlineData("synchronize")]
    [InlineData("edited")]
    public async Task Pull_request_changes_run_the_review(string action)
    {
        var (exit, model) = await Run("pull_request_target", PrEvent(action));

        Assert.Equal(0, exit);
        Assert.Single(model.Requests);
        Assert.Equal(1, ChecksNamed("ai-review"));
        Assert.Equal(1, ChecksNamed("developer-approval"));
    }

    [Fact]
    public async Task A_label_change_re_evaluates_without_calling_the_model()
    {
        await Run("pull_request_target", PrEvent("opened"));

        var (exit, model) = await Run("pull_request_target", PrEvent("labeled"));

        Assert.Equal(0, exit);
        Assert.Empty(model.Requests);
        Assert.Equal(2, ChecksNamed("ai-review"));
    }

    [Theory]
    [InlineData("/override 0123456789ab some justification here", "framework-bot[bot]", true)]
    [InlineData("/override 0123456789ab some justification here", "dev", false)]
    public async Task Comments_from_bots_or_outside_PRs_do_nothing(string body, string by, bool onPr)
    {
        await Run("pull_request_target", PrEvent("opened"));

        var (exit, model) = await Run("issue_comment", CommentEvent(body, by, onPr));

        Assert.Equal(0, exit);
        Assert.Empty(model.Requests);
        Assert.Equal(1, ChecksNamed("ai-review"));            // no re-evaluation
        Assert.Equal(1, ChecksNamed("developer-approval"));
    }

    [Fact]
    public async Task Any_comment_covers_a_command_whose_own_run_never_happened()
    {
        await Run("pull_request_target", PrEvent("opened"));
        var head = _gh.Prs[7].HeadSha;
        await Run("issue_comment", CommentEvent($"/approve {head}"));
        _gh.Comment(7, "/unapprove");                          // its run was replaced while waiting

        await Run("issue_comment", CommentEvent("Looks good!", "someone"));

        Assert.Equal(FrameworkKit.Review.GitHub.CheckConclusion.Failure, _gh.Checks.Last(c => c.Name == "developer-approval").Conclusion);
    }

    [Fact]
    public async Task A_command_comment_re_evaluates_the_gate()
    {
        await Run("pull_request_target", PrEvent("opened"));

        var (_, model) = await Run("issue_comment", CommentEvent("/override 0123456789ab The finding no longer applies here"));

        Assert.Empty(model.Requests);
        Assert.Equal(2, ChecksNamed("ai-review"));
        Assert.Equal(FrameworkKit.Review.GitHub.CheckConclusion.Failure, _gh.Checks.Last(c => c.Name == "developer-approval").Conclusion);    // an /override is not an approval
    }

    [Fact]
    public async Task An_approve_comment_approves_without_calling_the_model()
    {
        await Run("pull_request_target", PrEvent("opened"));
        var head = _gh.Prs[7].HeadSha;

        var (exit, model) = await Run("issue_comment", CommentEvent($"Reviewed, good to go.\n/approve {head}"));

        Assert.Equal(0, exit);
        Assert.Empty(model.Requests);
        Assert.Equal(2, ChecksNamed("ai-review"));
        var approval = _gh.Checks.Last(c => c.Name == "developer-approval");
        Assert.Equal(("developer-approval", FrameworkKit.Review.GitHub.CheckConclusion.Success), (approval.Name, approval.Conclusion));
    }

    [Fact]
    public async Task One_comment_can_carry_both_an_override_and_an_approval()
    {
        await Run("pull_request_target", PrEvent("opened"));
        var head = _gh.Prs[7].HeadSha;

        await Run("issue_comment", CommentEvent($"/override 0123456789ab Not applicable after the refactor\n/approve {head}"));

        Assert.Equal(2, ChecksNamed("ai-review"));
        Assert.Equal(2, ChecksNamed("developer-approval"));
        Assert.Equal(FrameworkKit.Review.GitHub.CheckConclusion.Success, _gh.Checks.Last(c => c.Name == "developer-approval").Conclusion);
    }

    [Fact]
    public async Task A_command_before_any_review_exists_waits_for_the_review_job()
    {
        var (exit, _) = await Run("issue_comment", CommentEvent("/defer Provider outage confirmed on the status page"));

        Assert.Equal(0, exit);
        Assert.Equal(0, ChecksNamed("ai-review"));
    }

    [Theory]
    [InlineData("pull_request_target", "opened")]
    [InlineData("issue_comment", "created")]
    public async Task A_pull_request_into_another_branch_gets_no_checks(string eventName, string action)
    {
        _gh.AddPr(7, _repo.BaseSha, _gh.Prs[7].HeadSha, baseRef: "other");

        var (exit, model) = await Run(eventName, eventName == "pull_request_target" ? PrEvent(action) : CommentEvent($"/approve {_gh.Prs[7].HeadSha}"));

        Assert.Equal(0, exit);
        Assert.Empty(model.Requests);
        Assert.Empty(_gh.Checks);
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("deleted")]
    public async Task Changing_a_comment_with_a_command_re_evaluates(string action)
    {
        await Run("pull_request_target", PrEvent("opened"));
        var payload = CommentEvent($"/approve {_gh.Prs[7].HeadSha}");
        payload["action"] = action;

        await Run("issue_comment", payload);

        Assert.Equal(2, ChecksNamed("developer-approval"));
    }

    [Fact]
    public async Task An_older_caller_workflow_fails_with_a_message()
    {
        var error = await Assert.ThrowsAsync<UsageException>(() => Run("pull_request", PrEvent("opened")));

        Assert.Contains("pull_request_target", error.Message);
        Assert.Empty(_gh.Checks);
    }

    [Fact]
    public async Task Unknown_events_do_nothing()
    {
        var (exit, model) = await Run("release", new JsonObject { ["action"] = "published" });

        Assert.Equal(0, exit);
        Assert.Empty(model.Requests);
    }
}
