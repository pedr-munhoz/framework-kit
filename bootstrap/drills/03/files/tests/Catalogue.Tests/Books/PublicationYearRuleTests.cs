using Catalogue.Books;
using Xunit;

namespace Catalogue.Tests.Books;

public class PublicationYearRuleTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PublicationYearRule RuleAt(string utcInstant) =>
        new(new FixedClock(DateTimeOffset.Parse(utcInstant, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(1, true)]
    [InlineData(1965, true)]
    [InlineData(2026, true)]
    [InlineData(2027, false)]
    public void Accepts_years_up_to_the_current_year(int year, bool allowed)
    {
        Assert.Equal(allowed, RuleAt("2026-11-20T12:00:00Z").Allows(year));
    }

    [Fact]
    public void Next_year_is_still_rejected_in_the_last_second_of_the_year()
    {
        Assert.False(RuleAt("2026-12-31T23:59:59Z").Allows(2027));
    }

    [Fact]
    public void The_new_year_is_accepted_from_its_first_second()
    {
        Assert.True(RuleAt("2027-01-01T00:00:00Z").Allows(2027));
    }
}
