using System.Globalization;

namespace Catalogue.Pricing;

public static class PriceFormatter
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Format(decimal amount) =>
        "R$ " + Math.Round(amount, 2).ToString("N2", PtBr);
}
