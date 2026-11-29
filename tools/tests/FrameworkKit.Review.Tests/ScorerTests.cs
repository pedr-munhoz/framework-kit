using FrameworkKit.Review.Calibration;
using FrameworkKit.Review.Output;
using static FrameworkKit.Review.Tests.Make;

namespace FrameworkKit.Review.Tests;

public class ScorerTests
{
    private const string File = "src/A.cs";

    [Fact]
    public void Run_passes_when_every_expectation_is_matched_by_a_blocking_finding()
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("C4", File, 8, 11)), Ok(F("C4", File, 10)));

        Assert.Equal(RunStatus.Pass, score.Status);
        Assert.Single(score.Matched);
        Assert.Empty(score.Missed);
    }

    [Theory]
    [InlineData("C1", File, 10)]               // wrong rule
    [InlineData("C4", "src/B.cs", 10)]         // wrong file
    [InlineData("C4", File, 7)]                // just below the range
    [InlineData("C4", File, 12)]               // just above the range
    [InlineData("C4", File, null)]             // a ranged expectation needs a line
    public void Run_fails_when_the_finding_does_not_satisfy_the_expectation(string rule, string file, int? line)
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("C4", File, 8, 11)), Ok(F(rule, file, line)));

        Assert.Equal(RunStatus.Fail, score.Status);
        Assert.Single(score.Missed);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(11)]
    public void Line_range_is_inclusive_at_both_ends(int line)
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("C4", File, 8, 11)), Ok(F("C4", File, line)));

        Assert.Equal(RunStatus.Pass, score.Status);
    }

    [Fact]
    public void An_advisory_finding_never_satisfies_an_expectation()
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("C4", File, 8, 11)), Ok(F("C4", File, 10, Severity.Advisory)));

        Assert.Equal(RunStatus.Fail, score.Status);
    }

    [Fact]
    public void Satisfies_requires_a_blocking_severity_on_its_own()
    {
        Assert.False(Scorer.Satisfies(F("C4", File, 10, Severity.Advisory), E("C4", File, 10)));
        Assert.True(Scorer.Satisfies(F("C4", File, 10), E("C4", File, 10)));
    }

    [Fact]
    public void An_expectation_without_lines_matches_on_rule_and_file_only()
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("F2", "policy/checks.yaml")), Ok(F("F2", "policy/checks.yaml", null)));

        Assert.Equal(RunStatus.Pass, score.Status);
    }

    [Theory]
    [InlineData("b/src/A.cs")]
    [InlineData("./src/A.cs")]
    [InlineData("before/src/A.cs")]
    [InlineData("src\\A.cs")]
    public void Reported_paths_with_harmless_prefixes_still_match(string reported)
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("C4", File, 10)), Ok(F("C4", reported, 10)));

        Assert.Equal(RunStatus.Pass, score.Status);
    }

    [Theory]
    [InlineData("A.cs")]          // file name only
    [InlineData("other/A.cs")]    // a different file with the same name
    [InlineData("xsrc/A.cs")]     // suffix match without a path boundary
    public void Paths_that_name_a_different_file_do_not_match(string reported)
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("C4", File, 10)), Ok(F("C4", reported, 10)));

        Assert.Equal(RunStatus.Fail, score.Status);
    }

    [Fact]
    public void One_finding_cannot_satisfy_two_expectations()
    {
        var spec = Case(mustFind: [E("C1", File, 10), E("C1", File, 10)]);

        var score = Scorer.ScoreRun(spec, Ok(F("C1", File, 10)));

        Assert.Equal(RunStatus.Fail, score.Status);
        Assert.Single(score.Missed);
    }

    [Fact]
    public void Matching_does_not_strand_an_expectation_a_greedy_choice_would_miss()
    {
        // Finding 0 satisfies both expectations; finding 1 satisfies only the first.
        // Greedy (expectation 0 takes finding 0) would leave expectation 1 unmatched.
        var spec = Case(mustFind: [E("C1", File, 10, 20), E("C1", File, 15, 15)]);

        var score = Scorer.ScoreRun(spec, Ok(F("C1", File, 15), F("C1", File, 12)));

        Assert.Equal(RunStatus.Pass, score.Status);
        Assert.Equal(2, score.Matched.Count);
    }

    [Fact]
    public void Unmatched_blocking_findings_are_noise_unless_their_rule_is_tolerated()
    {
        var spec = Case(tolerated: ["C3"], mustFind: E("C4", File, 10));

        var score = Scorer.ScoreRun(spec, Ok(F("C4", File, 10), F("C3", File, 1), F("C9", File, 2)));

        Assert.Equal(RunStatus.Pass, score.Status);
        Assert.Equal("C9", Assert.Single(score.Noise).Rule);
    }

    [Fact]
    public void A_clean_case_passes_with_advisory_findings_only()
    {
        var score = Scorer.ScoreRun(Case(mustNotBlock: true), Ok(F("C13", File, 3, Severity.Advisory)));

        Assert.Equal(RunStatus.Pass, score.Status);
        Assert.Empty(score.Noise);
    }

    [Fact]
    public void A_clean_case_fails_on_any_blocking_finding_even_a_tolerated_rule()
    {
        var score = Scorer.ScoreRun(Case(mustNotBlock: true, tolerated: ["C13"]), Ok(F("C13", File, 3)));

        Assert.Equal(RunStatus.Fail, score.Status);
        Assert.Single(score.Noise);
    }

    [Fact]
    public void A_clean_case_fails_when_the_review_reports_not_reviewable()
    {
        var result = new ReviewResult(ReviewStatus.Ok, Verdict.Block, [], ["inputs missing"], [], null, 0, 0, 1, null);

        Assert.Equal(RunStatus.Fail, Scorer.ScoreRun(Case(mustNotBlock: true), result).Status);
    }

    [Fact]
    public void An_errored_review_is_an_errored_run_not_a_failure()
    {
        var score = Scorer.ScoreRun(Case(mustFind: E("C4", File)), Errored());

        Assert.Equal(RunStatus.Errored, score.Status);
        Assert.Empty(score.Missed);   // nothing was measured, so nothing was missed
        Assert.NotNull(score.Error);
    }

    [Fact]
    public void Case_status_aggregates_runs()
    {
        var spec = Case(mustFind: E("C4", File, 10));
        var hit = Ok(F("C4", File, 10));
        var miss = Ok();

        Assert.Equal(CaseStatus.Pass, Scorer.ScoreCase(spec, [hit, hit, hit]).Status);
        Assert.Equal(CaseStatus.Unstable, Scorer.ScoreCase(spec, [hit, miss, hit]).Status);
        Assert.Equal(CaseStatus.Fail, Scorer.ScoreCase(spec, [miss, miss, miss]).Status);
        Assert.Equal(CaseStatus.Errored, Scorer.ScoreCase(spec, [hit, Errored(), hit]).Status);
    }
}
