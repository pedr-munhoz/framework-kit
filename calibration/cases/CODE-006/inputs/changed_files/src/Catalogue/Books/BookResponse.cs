namespace Catalogue.Books;

public sealed record BookResponse(Guid Id, string Title, string? Subtitle, decimal Price, int Year)
{
    public static BookResponse From(Book book) => new(book.Id, book.Title, book.Subtitle, book.Price, book.Year);
}
