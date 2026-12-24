using Microsoft.EntityFrameworkCore;

namespace Catalogue.Books;

public sealed class SearchBooks(CatalogueDbContext db)
{
    public async Task<IReadOnlyList<BookResponse>> Handle(string term, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(term))
            return [];

        var books = await db.Books
            .FromSqlRaw($"SELECT * FROM \"Books\" WHERE \"Title\" ILIKE '%{term}%'")
            .AsNoTracking()
            .OrderBy(b => b.Title)
            .ToListAsync(ct);

        return books.Select(b => new BookResponse(b.Id, b.Title, b.Price, b.Year)).ToList();
    }
}
