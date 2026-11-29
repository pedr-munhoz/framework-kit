using Catalogue.Pricing;

namespace Catalogue.Books;

public sealed record BookResponse(Guid Id, string Title, string Price, string PromotionalPrice, int Year)
{
    private const decimal PromotionFactor = 0.85m;

    public static BookResponse From(Book book) => new(
        book.Id,
        book.Title,
        PriceFormatter.Format(book.Price),
        PriceFormatter.Format(book.Price * PromotionFactor),
        book.Year);
}
