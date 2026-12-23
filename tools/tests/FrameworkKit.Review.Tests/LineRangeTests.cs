using FrameworkKit.Review.Calibration;

namespace FrameworkKit.Review.Tests;

public sealed class LineRangeTests
{
    private static readonly Expectation TwoPlaces = new("C1", "a.cs", (12, 13), [(19, 24)]);

    [Theory]
    [InlineData(12, true)]
    [InlineData(22, true)]
    [InlineData(17, false)]   // between the ranges: another defect's line
    [InlineData(25, false)]
    [InlineData(null, false)]
    public void Either_range_is_accepted_and_nothing_between(int? line, bool accepted) =>
        Assert.Equal(accepted, TwoPlaces.AcceptsLine(line));

    [Fact]
    public void The_case_file_can_list_further_ranges()
    {
        var root = Directory.GetCurrentDirectory();
        while (!Directory.Exists(Path.Combine(root, "calibration", "cases"))) root = Path.GetDirectoryName(root)!;

        var spec = CaseSpec.Load(Path.Combine(root, "calibration", "cases", "CODE-010"));

        Assert.Contains(spec.MustFind, e => e.ToString().EndsWith(":12-13 or 19-24", StringComparison.Ordinal));
    }
}
