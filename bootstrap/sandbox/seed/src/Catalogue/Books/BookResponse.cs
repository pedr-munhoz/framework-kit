using System.Globalization;

namespace Catalogue.Books;

public sealed record BookResponse(Guid Id, string Title, string Price, string PromotionalPrice, int Year)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private const decimal PromotionFactor = 0.85m;

    public static BookResponse From(Book book) => new(
        book.Id,
        book.Title,
        "R$ " + Math.Round(book.Price, 2, MidpointRounding.AwayFromZero).ToString("N2", PtBr),
        "R$ " + Math.Round(book.Price * PromotionFactor, 2, MidpointRounding.AwayFromZero).ToString("N2", PtBr),
        book.Year);
}
