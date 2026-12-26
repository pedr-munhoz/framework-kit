using Catalogue.Books;
using Xunit;

namespace Catalogue.Tests.Books;

public class PublicationYearRuleTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly PublicationYearRule Rule =
        new(new FixedClock(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)));

    [Theory]
    [InlineData(1965)]
    [InlineData(2025)]
    [InlineData(2026)]
    public void Accepts_years_up_to_the_current_year(int year) => Assert.True(Rule.Allows(year));

    [Theory]
    [InlineData(2030)]
    [InlineData(2100)]
    public void Rejects_years_in_the_future(int year) => Assert.False(Rule.Allows(year));
}
