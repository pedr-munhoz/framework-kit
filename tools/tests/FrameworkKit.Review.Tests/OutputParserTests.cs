using FrameworkKit.Review.Output;

namespace FrameworkKit.Review.Tests;

public class OutputParserTests
{
    private static readonly IReadOnlySet<string> Rules = new HashSet<string> { "C1", "C13", "G1" };
    private const string Identity = "code-review@1";

    private static OutputParser.Parsed Parse(string text) => OutputParser.Parse(text, Rules, Identity);

    [Fact]
    public void Parses_a_valid_output_and_computes_the_verdict_itself()
    {
        var parsed = Parse("""
            {"prompt":"code-review@1","verdict":"block","findings":[
              {"rule":"C1","severity":"blocking","file":"src/A.cs","line":4,"evidence":"x"},
              {"rule":"C13","severity":"advisory","file":"src/A.cs","line":null}
            ],"not_reviewable":[]}
            """);

        Assert.Equal(Verdict.Block, parsed.Verdict);
        Assert.Equal(2, parsed.Findings.Count);
        Assert.Equal(4, parsed.Findings[0].Line);
        Assert.Null(parsed.Findings[1].Line);
        Assert.Empty(parsed.Warnings);
    }

    [Fact]
    public void Accepts_one_surrounding_code_fence()
    {
        var parsed = Parse("```json\n{\"verdict\":\"pass\",\"findings\":[],\"not_reviewable\":[]}\n```");

        Assert.Equal(Verdict.Pass, parsed.Verdict);
    }

    [Theory]
    [InlineData("Here is my review: {\"verdict\":\"pass\",\"findings\":[]}")]
    [InlineData("The change looks fine.")]
    [InlineData("[]")]
    [InlineData("{\"verdict\":\"pass\"}")]
    [InlineData("{\"verdict\":\"approve\",\"findings\":[]}")]
    [InlineData("{\"findings\":[{\"rule\":\"C1\",\"severity\":\"critical\"}]}")]
    [InlineData("{\"findings\":[{\"rule\":\"S3\",\"severity\":\"blocking\"}]}")]
    [InlineData("{\"findings\":[{\"severity\":\"blocking\"}]}")]
    [InlineData("{\"findings\":[{\"rule\":\"C1\",\"severity\":\"blocking\",\"line\":\"12\"}]}")]
    [InlineData("{\"findings\":[{\"rule\":\"C1\",\"severity\":\"blocking\",\"line\":0}]}")]
    [InlineData("{\"findings\":[],\"not_reviewable\":\"missing map\"}")]
    public void Rejects_output_that_is_not_exactly_the_specified_object(string text)
    {
        Assert.Throws<OutputParser.InvalidOutputException>(() => Parse(text));
    }

    [Fact]
    public void A_pass_verdict_with_a_blocking_finding_is_treated_as_block_and_warned()
    {
        var parsed = Parse("""{"verdict":"pass","findings":[{"rule":"G1","severity":"blocking","file":"a","line":1}]}""");

        Assert.Equal(Verdict.Block, parsed.Verdict);
        Assert.Contains("disagrees", Assert.Single(parsed.Warnings));
    }

    [Fact]
    public void Not_reviewable_entries_block()
    {
        var parsed = Parse("""{"verdict":"block","findings":[],"not_reviewable":["Example Map missing"]}""");

        Assert.Equal(Verdict.Block, parsed.Verdict);
        Assert.Equal("Example Map missing", Assert.Single(parsed.NotReviewable));
    }

    [Fact]
    public void Warns_when_the_output_names_a_different_prompt()
    {
        var parsed = Parse("""{"prompt":"code-review@2","verdict":"pass","findings":[]}""");

        Assert.Contains("code-review@2", Assert.Single(parsed.Warnings));
    }
}
