using FrameworkKit.Review.Git;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Pr;
using FrameworkKit.Review.Routing;

namespace FrameworkKit.Review.Tests;

public class GlobTests
{
    [Theory]
    [InlineData("specs/**", "specs/catalogue/add_book.feature", true)]
    [InlineData("specs/**", "specs/a.feature", true)]
    [InlineData("specs/**", "specs", false)]
    [InlineData("specs/**", "specs/", false)]
    [InlineData("specs/**", "other/specs/a.feature", false)]
    [InlineData("**/*.csproj", "Catalogue.csproj", true)]
    [InlineData("**/*.csproj", "src/Catalogue/Catalogue.csproj", true)]
    [InlineData("**/*.csproj", "src/Catalogue/Catalogue.csproj.user", false)]
    [InlineData("src/*/Program.cs", "src/Catalogue.Api/Program.cs", true)]
    [InlineData("src/*/Program.cs", "src/a/b/Program.cs", false)]
    [InlineData("CLAUDE.md", "CLAUDE.md", true)]
    [InlineData("CLAUDE.md", "docs/CLAUDE.md", false)]
    [InlineData("CLAUDE.md", "claude.md", false)]
    [InlineData(".github/**", ".github/workflows/ci.yml", true)]
    [InlineData("policy/flag?.yaml", "policy/flags.yaml", true)]
    [InlineData("a.b/**", "aXb/c", false)]
    [InlineData("src/**/Migrations/*.cs", "src/Catalogue/Migrations/0001.cs", true)]
    [InlineData("src/**/Migrations/*.cs", "src/Migrations/0001.cs", true)]
    public void Matches_paths_like_git(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, new Glob(pattern).IsMatch(path));
    }
}

public class RouterTests
{
    private static readonly ReviewPolicy Policy = ReviewPolicy.Load(Kit.Root);

    private static ChangedFile M(string path) => new(path, path, ChangeKind.Modified);

    [Fact]
    public void Each_file_goes_to_every_prompt_that_claims_it()
    {
        var routed = PromptRouter.Route([M("specs/a.feature"), M("src/A.cs"), M("policy/review.yaml"), M(".github/workflows/ci.yml")], Policy);

        Assert.Equal(new[] { "code", "framework", "spec" }, routed.Keys.Order(StringComparer.Ordinal).ToList());
        Assert.Equal(new[] { "specs/a.feature" }, routed["spec"].Select(f => f.Path).ToList());
        Assert.Equal(new[] { "src/A.cs" }, routed["code"].Select(f => f.Path).ToList());
        Assert.Equal(new[] { "policy/review.yaml", ".github/workflows/ci.yml" }, routed["framework"].Select(f => f.Path).ToList());
    }

    [Fact]
    public void Files_no_prompt_claims_still_get_the_code_review()
    {
        var routed = PromptRouter.Route([M("README.md"), M("Directory.Packages.props")], Policy);

        Assert.Equal("code", Assert.Single(routed.Keys));
        Assert.Equal(2, routed["code"].Count);
    }

    [Fact]
    public void A_rename_out_of_a_framework_path_is_still_a_framework_change()
    {
        var routed = PromptRouter.Route([new ChangedFile("docs/old-review.yaml", "policy/review.yaml", ChangeKind.Renamed)], Policy);

        Assert.True(routed.ContainsKey("framework"));
    }

    [Fact]
    public void A_policy_without_the_fallback_code_prompt_is_rejected()
    {
        using var kit = new KitCopy();
        kit.Replace("policy/review.yaml", "  code:\n", "  implementation:\n");

        Assert.Throws<PolicyException>(() => PromptRouter.Route([M("README.md")], ReviewPolicy.Load(kit.Root)));
    }
}

public class PrContextTests
{
    [Theory]
    [InlineData("feat: add books", "feat")]
    [InlineData("refactor(pricing): extract formatter", "refactor")]
    [InlineData("fix!: breaking", "fix")]
    [InlineData("Add books", null)]
    [InlineData("feat:missing space", null)]
    public void Declared_type_comes_from_the_conventional_title(string title, string? expected)
    {
        var pr = new PrContext(1, title, "", [], "dev", "a", "b", null);

        Assert.Equal(expected, pr.DeclaredType);
    }

    [Fact]
    public void Story_and_feedback_records_are_read_from_the_body()
    {
        const string body = "Some text\nStory: #12\n\nFeedback-Record: feedback/OB-0003.md\nFeedback-Record: feedback/OB-0004.md\n";

        Assert.Equal(12, PrContext.StoryNumber(body));
        Assert.Equal(new[] { "feedback/OB-0003.md", "feedback/OB-0004.md" }, PrContext.FeedbackRecords(body));
        Assert.Null(PrContext.StoryNumber("see #12 for context"));
    }

    [Theory]
    [InlineData("# Traceability: #12\nFeature: x", 12, true)]
    [InlineData("# Traceability: CAT-12\nFeature: x", 12, true)]
    [InlineData("# Traceability: CAT-120\nFeature: x", 12, false)]
    [InlineData("# Traceability: #13\nFeature: x", 12, false)]
    [InlineData("Feature: x\n  # mentions #12", 12, false)]
    public void Specs_are_linked_to_a_story_by_their_traceability_tag(string content, int issue, bool expected)
    {
        Assert.Equal(expected, PrInputBuilder.TracesTo(content, issue));
    }
}

public class ExcerpterTests
{
    private static string Lines(int n) => string.Join('\n', Enumerable.Range(1, n).Select(i => $"line {i}"));

    [Fact]
    public void Content_under_the_limit_is_unchanged()
    {
        var text = Lines(10);

        Assert.Equal(text, Excerpter.Apply(text, [(5, 1)], 10_000, 3));
    }

    [Fact]
    public void Large_content_keeps_marked_windows_around_changes_and_merges_neighbours()
    {
        var text = Lines(1000);

        var excerpt = Excerpter.Apply(text, [(100, 2), (105, 1), (900, 1)], 2_000, 3);

        Assert.Contains("[EXCERPT: lines 97-108 of 1000]", excerpt);
        Assert.Contains("[EXCERPT: lines 897-903 of 1000]", excerpt);
        Assert.Contains("line 100\n", excerpt);
        Assert.DoesNotContain("line 500\n", excerpt);
        Assert.Equal(2, excerpt.Split("[END EXCERPT]").Length - 1);
    }

    [Fact]
    public void Hunk_ranges_are_read_for_either_side()
    {
        const string diff = "@@ -10,3 +12,5 @@ ctx\n-a\n+b\n@@ -40 +44,0 @@\n-c\n";

        Assert.Equal(new[] { (12, 5), (44, 0) }, Excerpter.HunkRanges(diff, newSide: true));
        Assert.Equal(new[] { (10, 3), (40, 1) }, Excerpter.HunkRanges(diff, newSide: false));
    }
}
