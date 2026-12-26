using FrameworkKit.Review.Calibration;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Prompts;

namespace FrameworkKit.Review.Tests;

public class ConfigurationTests
{
    [Fact]
    public void The_kit_configuration_loads()
    {
        var config = ReviewConfiguration.Load("candidate", Kit.Root);

        Assert.Equal(new[] { "code", "framework", "spec" }, config.Prompts.Keys.Order(StringComparer.Ordinal).ToList());
        Assert.Equal(3, config.Policy.Calibration.RunsPerCase);
        Assert.Equal(new[] { "CODE-001", "CODE-002", "CODE-003", "CODE-004", "CODE-005", "CODE-006", "CODE-007", "CODE-008", "CODE-009", "CODE-010", "CODE-011", "CODE-012", "FW-001", "FW-002", "FW-003", "FW-004", "FW-005", "FW-006", "FW-007", "FW-008", "SPEC-001", "SPEC-002", "SPEC-003", "SPEC-004", "SPEC-005", "SPEC-006", "SPEC-007" }, config.Cases.Select(c => c.Id).ToList());
    }

    [Fact]
    public void Rule_catalogs_are_read_from_the_prompt_tables()
    {
        var config = ReviewConfiguration.Load("candidate", Kit.Root);

        Assert.Equal(Ids("S", 10).Append("G1").Order(), config.Prompts["spec"].RuleIds.Order());
        Assert.Equal(Ids("C", 13).Append("G1").Order(), config.Prompts["code"].RuleIds.Order());
        Assert.Equal(Ids("F", 8).Append("G1").Order(), config.Prompts["framework"].RuleIds.Order());
    }

    [Fact]
    public void Every_expected_rule_in_every_case_exists_in_its_prompt()
    {
        var config = ReviewConfiguration.Load("candidate", Kit.Root);

        foreach (var c in config.Cases)
            foreach (var e in c.MustFind)
                Assert.Contains(e.Rule, config.Prompts[c.Prompt].RuleIds);
    }

    [Fact]
    public void Every_authored_case_in_the_catalog_has_a_folder_and_vice_versa()
    {
        var catalog = File.ReadAllText(Path.Combine(Kit.Root, "calibration", "catalog.yaml"));
        var authored = System.Text.RegularExpressions.Regex
            .Matches(catalog, @"id: (?<id>[A-Z]+-\d+), prompt: \w+, status: authored")
            .Select(m => m.Groups["id"].Value).Order().ToList();
        var folders = Directory.EnumerateDirectories(Path.Combine(Kit.Root, "calibration", "cases"))
            .Select(d => Path.GetFileName(d)!).Order().ToList();

        Assert.Equal(authored, folders);
    }

    [Fact]
    public void A_prompt_whose_header_version_disagrees_with_review_yaml_is_rejected()
    {
        var text = "<!-- prompt: code-review | version: 2 -->\n| **C1** | x | blocking |";

        Assert.Throws<PolicyException>(() => PromptFile.Parse("code", text, declaredVersion: 1));
    }

    [Theory]
    [InlineData("claude-opus-latest")]
    [InlineData("latest")]
    public void A_moving_model_alias_is_rejected(string model)
    {
        using var kit = new KitCopy();
        kit.Replace("policy/review.yaml", $"model: {Kit.Model}", $"model: {model}");

        Assert.Throws<PolicyException>(() => ReviewPolicy.Load(kit.Root));
    }

    [Fact]
    public void A_case_targeting_an_unknown_prompt_is_rejected()
    {
        using var kit = new KitCopy();
        kit.Replace("calibration/cases/CODE-011/case.yaml", "prompt: code", "prompt: security");

        Assert.Throws<PolicyException>(() => ReviewConfiguration.Load("candidate", kit.Root));
    }

    [Fact]
    public void A_case_that_neither_expects_findings_nor_must_stay_clean_is_rejected()
    {
        using var kit = new KitCopy();
        kit.Replace("calibration/cases/CODE-011/case.yaml", "must_not_block: true", "must_not_block: false");

        Assert.Throws<InvalidDataException>(() => CaseSpec.LoadAll(kit.Root));
    }

    private static IEnumerable<string> Ids(string prefix, int count) =>
        Enumerable.Range(1, count).Select(i => $"{prefix}{i}");
}
