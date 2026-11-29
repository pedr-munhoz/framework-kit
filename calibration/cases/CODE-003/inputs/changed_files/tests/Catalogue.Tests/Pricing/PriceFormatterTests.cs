using Catalogue.Pricing;
using Xunit;

namespace Catalogue.Tests.Pricing;

public class PriceFormatterTests
{
    [Theory]
    [InlineData("39.90", "R$ 39,90")]
    [InlineData("1234.5", "R$ 1.234,50")]
    [InlineData("0.01", "R$ 0,01")]
    public void Formats_amount_in_reais(string amount, string expected)
    {
        Assert.Equal(expected, PriceFormatter.Format(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }
}
