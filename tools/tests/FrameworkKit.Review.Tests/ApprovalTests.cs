using FrameworkKit.Review.Gate;
using FrameworkKit.Review.Git;
using FrameworkKit.Review.GitHub;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Tests;

public class ApprovalTests
{
    private const string Head = "3f9a2c71d04be8a6c1f2e3d4a5b6c7d8e9f0a1b2";
    private const string Older = "9b1e0d4c2a7f6e5d4c3b2a1f0e9d8c7b6a5f4e3d";

    private static ApprovalDecision Eval(params IssueComment[] comments) => Approval.Evaluate(comments, Head, G.Settings);

    private static IssueComment C(string body, string by = "dev", int minutes = 5) => G.Comment(body, by, G.T0.AddMinutes(minutes));

    [Theory]
    [InlineData("/approve 3f9a2c71d04be8a6c1f2e3d4a5b6c7d8e9f0a1b2 ")]
    [InlineData("/approve 3F9A2C71D04BE8A6C1F2E3D4A5B6C7D8E9F0A1B2")]
    [InlineData("/approve 3f9a2c71d04be8a6c1f2e3d4a5b6c7d8e9f0a1b2")]
    [InlineData("Looked at the diff and the AI findings.\n  /approve 3f9a2c71d04be8a6c1f2e3d4a5b6c7d8e9f0a1b2  ")]
    public void An_approval_naming_the_head_commit_counts(string body)
    {
        var d = Eval(C(body));

        Assert.True(d.Approved);
        Assert.Equal("Approved by the developer", d.Title);
        Assert.Contains("Approved by @dev", d.Summary);
    }

    [Fact]
    public void An_edited_comment_cannot_approve_but_can_still_withdraw()
    {
        Assert.False(Eval(C($"/approve {Head}") with { Edited = true }).Approved);
        Assert.False(Eval(C($"/approve {Head}", minutes: 1), C("/unapprove", minutes: 2) with { Edited = true }).Approved);
    }

    [Fact]
    public void A_bare_approve_does_not_count_and_says_which_commit_to_name()
    {
        var d = Eval(C("/approve"));

        Assert.False(d.Approved);
        Assert.Contains("/approve 3f9a2c7", Assert.Single(d.Notes));
        Assert.Contains("/approve 3f9a2c71d04b", d.Summary);
    }

    [Fact]
    public void An_approval_of_an_earlier_commit_does_not_carry_over_to_a_new_push()
    {
        var d = Eval(C($"/approve {Older}"));

        Assert.False(d.Approved);
        Assert.Contains("different commit", Assert.Single(d.Notes));
    }

    [Theory]
    [InlineData("/approve 3f9a2c71d04b")]    // a prefix can be matched by another commit
    [InlineData("/approve 3f9a2cz")]
    [InlineData("/approve 3f9a2c71d04be8a6c1f2e3d4a5b6c7d8e9f0a1b2 and the rest")]
    [InlineData("/approved")]
    public void Malformed_approvals_are_rejected_not_guessed(string body)
    {
        var d = Eval(C(body));

        Assert.False(d.Approved);
        Assert.Contains("malformed", Assert.Single(d.Notes));
    }

    [Theory]
    [InlineData("ai-agent[bot]")]
    [InlineData("someone")]
    public void Only_the_developer_can_approve(string by)
    {
        var d = Eval(C($"/approve {Head}", by));

        Assert.False(d.Approved);
        Assert.Contains("only @dev can approve", Assert.Single(d.Notes));
    }

    [Fact]
    public void The_developer_login_is_matched_case_insensitively()
    {
        Assert.True(Eval(C($"/approve {Head}", "DEV")).Approved);
    }

    [Fact]
    public void Unapprove_withdraws_and_the_latest_command_wins()
    {
        Assert.False(Eval(C($"/approve {Head}", minutes: 1), C("/unapprove", minutes: 2)).Approved);
        Assert.True(Eval(C("/unapprove", minutes: 1), C($"/approve {Head}", minutes: 2)).Approved);
        Assert.True(Eval(C($"/approve {Head}", minutes: 1), C("/unapprove", minutes: 2), C($"/approve {Head}", minutes: 3)).Approved);
    }

    [Fact]
    public void Comments_are_read_in_time_order_not_list_order()
    {
        var d = Eval(C("/unapprove", minutes: 9), C($"/approve {Head}", minutes: 1));

        Assert.False(d.Approved);
    }

    [Fact]
    public void An_approval_for_an_older_commit_does_not_withdraw_a_valid_one()
    {
        var d = Eval(C($"/approve {Head}", minutes: 1), C($"/approve {Older}", minutes: 2));

        Assert.True(d.Approved);
    }

    [Fact]
    public void Commands_must_start_their_line()
    {
        var d = Eval(C("I will /approve 3f9a2c7 once CI is green"));

        Assert.False(d.Approved);
        Assert.Empty(d.Notes);
    }

    [Fact]
    public void Without_comments_the_check_awaits_approval()
    {
        var d = Eval();

        Assert.False(d.Approved);
        Assert.Equal("Awaiting developer approval", d.Title);
    }
}

/// <summary>The approval check through the service: real git repository, fake GitHub.</summary>
public class ApprovalServiceTests : IDisposable
{
    private readonly TempRepo _repo = new();
    private readonly FakeGitHub _gh = new();

    public void Dispose() => _repo.Dispose();

    private PrReviewService Service() =>
        new(_gh, new ScriptedModel(ScriptedModel.Clean), new GitRepository(_repo.Root), FakeGitHub.Repo);

    [Fact]
    public async Task Approval_is_bound_to_the_commit_and_a_new_push_needs_a_new_one()
    {
        _repo.Write("src/Catalogue/Books/X.cs", "class X {}\n");
        var first = _repo.Commit("feat: x", "ai-agent[bot]");
        _gh.AddPr(7, _repo.BaseSha, first);

        var awaiting = await Service().EvaluateApprovalAsync(7, CancellationToken.None);
        Assert.False(awaiting.Approved);
        Assert.Equal(("developer-approval", CheckConclusion.Failure, first), (_gh.Checks[^1].Name, _gh.Checks[^1].Conclusion, _gh.Checks[^1].Sha));

        _gh.Comment(7, $"/approve {first}");
        Assert.True((await Service().EvaluateApprovalAsync(7, CancellationToken.None)).Approved);
        Assert.Equal((CheckConclusion.Success, first), (_gh.Checks[^1].Conclusion, _gh.Checks[^1].Sha));

        // The agent pushes again: the new head has no approval, and the old one is reported as not carrying over.
        _repo.Write("src/Catalogue/Books/Y.cs", "class Y {}\n");
        var second = _repo.Commit("feat: y", "ai-agent[bot]");
        _gh.Prs[7] = _gh.Prs[7] with { HeadSha = second };

        var again = await Service().EvaluateApprovalAsync(7, CancellationToken.None);
        Assert.False(again.Approved);
        Assert.Contains(again.Notes, n => n.Contains("does not carry over"));
        Assert.Equal((CheckConclusion.Failure, second), (_gh.Checks[^1].Conclusion, _gh.Checks[^1].Sha));
    }

    [Fact]
    public async Task The_approval_rules_come_from_the_base_commit()
    {
        _repo.Edit("policy/review.yaml", "developer_login: dev", "developer_login: ai-agent[bot]");
        var head = _repo.Commit("chore: let the agent approve", "ai-agent[bot]");
        _gh.AddPr(7, _repo.BaseSha, head);
        _gh.Comment(7, $"/approve {head}", by: "ai-agent[bot]");

        var d = await Service().EvaluateApprovalAsync(7, CancellationToken.None);

        Assert.False(d.Approved);
        Assert.Contains(d.Notes, n => n.Contains("only @dev can approve"));
    }

    [Fact]
    public async Task Fork_pull_requests_are_refused()
    {
        _repo.Write("src/Catalogue/Books/X.cs", "class X {}\n");
        _gh.AddPr(7, _repo.BaseSha, _repo.Commit("feat: x", "dev"), headRepo: "stranger/catalogue");

        await Assert.ThrowsAsync<FrameworkKit.Review.Policy.PolicyException>(() => Service().EvaluateApprovalAsync(7, CancellationToken.None));
    }
}
