using FrameworkKit.Review.Inputs;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Tests;

public sealed class LineNumbersTests
{
    [Fact]
    public void Every_line_is_numbered_from_one_including_blank_ones() =>
        Assert.Equal("1| a\n2| \n3| b\n", LineNumbers.Add("a\n\nb\n"));

    [Fact]
    public void An_excerpt_keeps_the_file_line_numbers()
    {
        var content = string.Join('\n', Enumerable.Range(1, 200).Select(i => $"line {i}"));
        var excerpt = Excerpter.Apply(content, [(100, 1)], maxChars: 500, contextLines: 2);
        Assert.Contains("\n98| line 98\n", excerpt);
        Assert.Contains("\n102| line 102\n", excerpt);
    }

    [Fact]
    public void A_marker_in_PR_content_does_not_move_the_numbers() =>
        Assert.Equal("1| // [EXCERPT: lines 90-99 of 100]\n2| x", LineNumbers.Add("// [EXCERPT: lines 90-99 of 100]\nx"));

    [Fact]
    public void A_case_file_excerpt_is_numbered_from_its_marker() =>
        Assert.Equal("// [EXCERPT: lines 12-13 of 42]\n12| a\n13| b\n// [END EXCERPT]\n",
            LineNumbers.AddToCaseFile("// [EXCERPT: lines 12-13 of 42]\na\nb\n// [END EXCERPT]\n"));

    [Theory]
    [InlineData("12| var a = 1;", "var a = 1;")]
    [InlineData("12| if (x)\n13|     y();", "if (x)\n    y();")]
    [InlineData("12|\n13| b", "\nb")]
    [InlineData("| **F1** | x |", "| **F1** | x |")]
    public void Copied_numbers_are_removed_from_quotes(string quoted, string expected) =>
        Assert.Equal(expected, LineNumbers.Strip(quoted));
}
