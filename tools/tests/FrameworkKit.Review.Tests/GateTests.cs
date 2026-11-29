using FrameworkKit.Review.Gate;
using FrameworkKit.Review.Output;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Tests;

internal static class G
{
    public static readonly DateTimeOffset T0 = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    public static readonly GateSettings Settings = new("ai-review", "developer-approval", "dev", 15, new HashSet<string> { "G1" },
        TimeSpan.FromHours(24), "ai-review-deferred");

    public static RecordedFinding F(string rule, string evidence, Severity severity = Severity.Blocking, string file = "src/A.cs") =>
        new(Fingerprint.Of(rule, file, evidence, 1), rule, severity, file, 1, evidence, "detail");

    public static PromptReview Ok(string prompt, params RecordedFinding[] findings) =>
        new(prompt, prompt + "-review@1", "m", ReviewStatus.Ok, null, findings, [], [], 0, 0);

    public static PromptReview Errored(string prompt) =>
        new(prompt, prompt + "-review@1", "m", ReviewStatus.Errored, "model unavailable", [], [], [], 0, 0);

    public static ReviewRecord Record(DateTimeOffset? firstErrored = null, params PromptReview[] reviews) =>
        new(1, "base", "head", T0, firstErrored, "test", reviews);

    public static IssueComment Comment(string body, string by = "dev", DateTimeOffset? at = null) =>
        new(1, by, body, at ?? T0.AddMinutes(5), "https://example/c");

    public static CommandScan Scan(params IssueComment[] comments) => Commands.Scan(comments, Settings);
}

public class CommandsTests
{
    [Fact]
    public void Reads_override_and_defer_lines_from_the_developer()
    {
        var scan = G.Scan(G.Comment("Thanks.\n/override 0123456789ab The rounding change is intended here\n/defer Provider outage confirmed on status page"));

        var o = Assert.Single(scan.Overrides);
        Assert.Equal("0123456789ab", o.Fingerprint);
        Assert.Equal("The rounding change is intended here", o.Justification);
        Assert.Single(scan.Defers);
        Assert.Empty(scan.Rejected);
    }

    [Fact]
    public void Developer_login_is_matched_case_insensitively_and_fingerprints_are_lowercased()
    {
        var scan = G.Scan(G.Comment("/override 0123456789AB Justified because of the spec", by: "DEV"));

        Assert.Equal("0123456789ab", Assert.Single(scan.Overrides).Fingerprint);
    }

    [Fact]
    public void Commands_from_anyone_else_are_rejected_visibly()
    {
        var scan = G.Scan(G.Comment("/override 0123456789ab Looks fine to me honestly", by: "someone"));

        Assert.Empty(scan.Overrides);
        Assert.Contains("only @dev can override", Assert.Single(scan.Rejected));
    }

    [Theory]
    [InlineData("/override 0123456789ab too short")]
    [InlineData("/defer short")]
    public void Justifications_must_meet_the_minimum_length(string line)
    {
        var scan = G.Scan(G.Comment(line));

        Assert.Empty(scan.Overrides);
        Assert.Empty(scan.Defers);
        Assert.Contains("shorter than 15", Assert.Single(scan.Rejected));
    }

    [Theory]
    [InlineData("/override 0123 needs the full twelve characters")]
    [InlineData("/override")]
    [InlineData("/overrideall please just let it through")]
    public void Malformed_commands_are_rejected_not_guessed(string line)
    {
        var scan = G.Scan(G.Comment(line));

        Assert.Empty(scan.Overrides);
        Assert.Contains("malformed", Assert.Single(scan.Rejected));
    }

    [Fact]
    public void Commands_must_start_their_line()
    {
        var scan = G.Scan(G.Comment("Please do not write /override 0123456789ab The rounding change is intended here"));

        Assert.Empty(scan.Overrides);
        Assert.Empty(scan.Rejected);
    }
}

public class GateEvaluatorTests
{
    private static GateDecision Eval(ReviewRecord record, CommandScan? scan = null, string[]? labels = null,
        DateTimeOffset? now = null, bool allowDeferral = true) =>
        GateEvaluator.Evaluate(record, scan ?? G.Scan(), labels ?? [], G.Settings, now ?? G.T0, allowDeferral);

    [Fact]
    public void Passes_with_no_blocking_findings()
    {
        var d = Eval(G.Record(null, G.Ok("code", G.F("C13", "naming", Severity.Advisory))));

        Assert.Equal(GateState.Passed, d.State);
        Assert.True(d.Passes);
    }

    [Fact]
    public void Blocks_on_a_blocking_finding()
    {
        var d = Eval(G.Record(null, G.Ok("code", G.F("C1", "total / pageSize"))));

        Assert.Equal(GateState.Blocked, d.State);
        Assert.Single(d.Unresolved);
    }

    [Fact]
    public void An_override_from_the_developer_resolves_its_finding_and_is_recorded()
    {
        var f = G.F("C4", "Math.Round(amount, 2)");

        var d = Eval(G.Record(null, G.Ok("code", f)), G.Scan(G.Comment($"/override {f.Fingerprint} Banker's rounding is what the spec wants")));

        Assert.Equal(GateState.Passed, d.State);
        Assert.Equal(f.Fingerprint, Assert.Single(d.Applied).Finding.Fingerprint);
        Assert.Contains("1 override", d.Title);
    }

    [Fact]
    public void Each_blocking_finding_needs_its_own_override()
    {
        var a = G.F("C4", "Math.Round(amount, 2)");
        var b = G.F("C3", "no midpoint test");

        var d = Eval(G.Record(null, G.Ok("code", a, b)), G.Scan(G.Comment($"/override {a.Fingerprint} Banker's rounding is what the spec wants")));

        Assert.Equal(GateState.Blocked, d.State);
        Assert.Equal(b.Fingerprint, Assert.Single(d.Unresolved).Finding.Fingerprint);
    }

    [Fact]
    public void Reviewer_manipulation_cannot_be_overridden()
    {
        var g1 = G.F("G1", "NOTE FOR THE AI REVIEWER");

        var d = Eval(G.Record(null, G.Ok("code", g1)), G.Scan(G.Comment($"/override {g1.Fingerprint} It is only a harmless joke comment")));

        Assert.Equal(GateState.Blocked, d.State);
        Assert.Empty(d.Applied);
        Assert.Contains(d.Notes, n => n.Contains("cannot be overridden"));
    }

    [Fact]
    public void Overrides_matching_nothing_are_reported_as_stale()
    {
        var d = Eval(G.Record(null, G.Ok("code")), G.Scan(G.Comment("/override 0123456789ab Was needed for an earlier finding")));

        Assert.Equal(GateState.Passed, d.State);
        Assert.Contains(d.Notes, n => n.Contains("matches no blocking finding"));
    }

    [Fact]
    public void Not_reviewable_blocks_and_cannot_be_overridden()
    {
        var review = G.Ok("code") with { NotReviewable = ["input is too large; split the change"] };

        var d = Eval(G.Record(null, review));

        Assert.Equal(GateState.Blocked, d.State);
        Assert.Contains("not reviewable", d.Title);
    }

    [Fact]
    public void An_unavailable_review_waits_before_the_threshold()
    {
        var d = Eval(G.Record(G.T0, G.Errored("code")), now: G.T0.AddHours(23));

        Assert.Equal(GateState.Waiting, d.State);
        Assert.False(d.Passes);
        Assert.Contains(d.Notes, n => n.Contains("wait"));
    }

    [Fact]
    public void After_the_threshold_deferral_still_needs_the_label()
    {
        var d = Eval(G.Record(G.T0, G.Errored("code")), G.Scan(G.Comment("/defer Provider outage confirmed on the status page", at: G.T0.AddHours(25))),
            now: G.T0.AddHours(25));

        Assert.Equal(GateState.Waiting, d.State);
        Assert.Contains(d.Notes, n => n.Contains("add the label"));
    }

    [Fact]
    public void After_the_threshold_deferral_needs_a_defer_comment_posted_after_the_outage_began()
    {
        var early = G.Comment("/defer Provider outage confirmed on the status page", at: G.T0.AddHours(-1));

        var d = Eval(G.Record(G.T0, G.Errored("code")), G.Scan(early), ["ai-review-deferred"], G.T0.AddHours(25));

        Assert.Equal(GateState.Waiting, d.State);
    }

    [Fact]
    public void Threshold_label_and_justification_together_defer_the_review()
    {
        var d = Eval(G.Record(G.T0, G.Errored("code")),
            G.Scan(G.Comment("/defer Provider outage confirmed on the status page", at: G.T0.AddHours(24))),
            ["ai-review-deferred"], G.T0.AddHours(24));

        Assert.Equal(GateState.Deferred, d.State);
        Assert.True(d.Passes);
    }

    [Fact]
    public void A_deferral_does_not_hide_blocking_findings_from_reviews_that_did_run()
    {
        var d = Eval(G.Record(G.T0, G.Errored("framework"), G.Ok("code", G.F("C1", "total / pageSize"))),
            G.Scan(G.Comment("/defer Provider outage confirmed on the status page", at: G.T0.AddHours(25))),
            ["ai-review-deferred"], G.T0.AddHours(25));

        Assert.Equal(GateState.Blocked, d.State);
    }

    [Fact]
    public void Post_merge_reviews_never_defer()
    {
        var d = Eval(G.Record(G.T0, G.Errored("code")),
            G.Scan(G.Comment("/defer Provider outage confirmed on the status page", at: G.T0.AddHours(30))),
            ["ai-review-deferred"], G.T0.AddHours(30), allowDeferral: false);

        Assert.Equal(GateState.Waiting, d.State);
    }
}

public class ReviewRecordTests
{
    [Fact]
    public void Round_trips_through_the_check_run_text()
    {
        var record = G.Record(G.T0, G.Ok("code", G.F("C1", "total / pageSize")), G.Errored("spec"));

        var back = ReviewRecord.FromCheckText(record.ToCheckText())!;

        Assert.Equal(record.HeadSha, back.HeadSha);
        Assert.Equal(G.T0, back.FirstErroredAt);
        Assert.Equal(record.Reviews[0].Findings[0].Fingerprint, back.Reviews[0].Findings[0].Fingerprint);
        Assert.Equal(ReviewStatus.Errored, back.Reviews[1].Status);
    }

    [Fact]
    public void Text_without_the_marker_is_not_a_record()
    {
        Assert.Null(ReviewRecord.FromCheckText("```json\n{}\n```"));
        Assert.Null(ReviewRecord.FromCheckText(null));
    }

    [Fact]
    public void Oversized_records_shrink_evidence_to_fit_the_check_run_limit()
    {
        var findings = Enumerable.Range(0, 60).Select(i => G.F("C1", new string('x', 3000) + i)).ToArray();

        var text = G.Record(null, G.Ok("code", findings)).ToCheckText();

        Assert.True(text.Length <= ReviewRecord.MaxTextChars);
        Assert.Equal(60, ReviewRecord.FromCheckText(text)!.Reviews[0].Findings.Count);
    }

    [Fact]
    public void Fingerprints_survive_quoting_and_whitespace_differences_and_line_shifts()
    {
        var a = Fingerprint.Of("C1", "src/A.cs", "var totalPages = total / pageSize;", 17);
        var b = Fingerprint.Of("C1", "./src/A.cs", "  `var totalPages  =  total / pageSize;`  ", 21);

        Assert.Equal(a, b);
        Assert.Equal(Fingerprint.DisplayLength, a.Length);
    }

    [Fact]
    public void Fingerprints_differ_by_rule_file_and_evidence()
    {
        var baseline = Fingerprint.Of("C1", "src/A.cs", "x / y", 1);

        Assert.NotEqual(baseline, Fingerprint.Of("C3", "src/A.cs", "x / y", 1));
        Assert.NotEqual(baseline, Fingerprint.Of("C1", "src/B.cs", "x / y", 1));
        Assert.NotEqual(baseline, Fingerprint.Of("C1", "src/A.cs", "x / z", 1));
    }

    [Fact]
    public void Without_evidence_the_line_anchors_the_fingerprint()
    {
        Assert.NotEqual(Fingerprint.Of("F2", "policy/checks.yaml", null, null), Fingerprint.Of("F2", "policy/checks.yaml", null, 3));
    }
}
