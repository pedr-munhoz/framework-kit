using FrameworkKit.Review.Calibration;

namespace FrameworkKit.Review.Tests;

public class ScopePlannerTests
{
    private static CalibrationPlan Plan(KitCopy candidate, ScopeMode mode = ScopeMode.Auto) =>
        ScopePlanner.Plan(
            ReviewConfiguration.Load("candidate", candidate.Root),
            ReviewConfiguration.Load("current", Kit.Root),
            mode);

    [Fact]
    public void No_change_means_no_cases()
    {
        using var kit = new KitCopy();

        var plan = Plan(kit);

        Assert.Empty(plan.Cases);
        Assert.Empty(plan.RemovedCaseIds);
    }

    [Fact]
    public void A_model_change_compares_every_case()
    {
        using var kit = new KitCopy();
        kit.Replace("policy/review.yaml", $"model: {Kit.Model}", "model: claude-opus-5-5");

        var plan = Plan(kit);

        Assert.Equal(27, plan.Cases.Count);
        Assert.All(plan.Cases, c => Assert.True(c.CompareWithCurrent));
    }

    [Fact]
    public void A_parameter_change_counts_as_a_model_change()
    {
        using var kit = new KitCopy();
        kit.Replace("policy/review.yaml", "max_output_tokens: 8000", "max_output_tokens: 4000");

        Assert.Equal(27, Plan(kit).Cases.Count);
    }

    [Fact]
    public void A_prompt_change_compares_only_that_prompts_cases()
    {
        using var kit = new KitCopy();
        kit.Replace("prompts/code-review.md", "No praise, no summaries", "No praise and no summaries");

        var plan = Plan(kit);

        Assert.Equal(new[] { "CODE-001", "CODE-002", "CODE-003", "CODE-004", "CODE-005", "CODE-006", "CODE-007", "CODE-008", "CODE-009", "CODE-010", "CODE-011", "CODE-012" }, plan.Cases.Select(c => c.Case.Id).ToList());
        Assert.All(plan.Cases, c => Assert.True(c.CompareWithCurrent));
    }

    [Fact]
    public void A_prompt_changed_without_a_version_bump_is_warned()
    {
        using var kit = new KitCopy();
        kit.Replace("prompts/code-review.md", "No praise, no summaries", "No praise and no summaries");

        Assert.Contains("without a version bump", Assert.Single(Plan(kit).Warnings));
    }

    [Fact]
    public void A_prompt_change_with_a_version_bump_is_not_warned()
    {
        using var kit = new KitCopy();
        kit.Replace("prompts/code-review.md", "No praise, no summaries", "No praise and no summaries");
        kit.Replace("prompts/code-review.md", "prompt: code-review | version: 2", "prompt: code-review | version: 3");
        kit.Replace("policy/review.yaml", "file: prompts/code-review.md\n    version: 2", "file: prompts/code-review.md\n    version: 3");

        var plan = Plan(kit);

        Assert.Empty(plan.Warnings);
        Assert.Equal(12, plan.Cases.Count);
    }

    [Fact]
    public void A_changed_case_with_unchanged_behavior_runs_candidate_only()
    {
        using var kit = new KitCopy();
        kit.Replace("calibration/cases/SPEC-002/case.yaml", "lines: [29, 32]", "lines: [29, 31]");

        var planned = Assert.Single(Plan(kit).Cases);

        Assert.Equal("SPEC-002", planned.Case.Id);
        Assert.False(planned.CompareWithCurrent);
        Assert.Equal("case changed", planned.Reason);
    }

    [Fact]
    public void A_case_changed_together_with_the_model_is_pointed_out()
    {
        using var kit = new KitCopy();
        kit.Replace("policy/review.yaml", $"model: {Kit.Model}", "model: claude-opus-5-5");
        kit.Replace("calibration/cases/SPEC-002/case.yaml", "lines: [29, 32]", "lines: [29, 31]");

        Assert.Contains("SPEC-002 is changed by this PR", Assert.Single(Plan(kit).Warnings));
    }

    [Fact]
    public void A_removed_case_is_reported()
    {
        using var kit = new KitCopy();
        Directory.Delete(kit.PathOf("calibration/cases/CODE-010"), recursive: true);

        var plan = Plan(kit);

        Assert.Equal("CODE-010", Assert.Single(plan.RemovedCaseIds));
    }

    [Fact]
    public void Scope_all_compares_unchanged_cases_too()
    {
        using var kit = new KitCopy();

        Assert.Equal(27, Plan(kit, ScopeMode.All).Cases.Count);
    }
}
