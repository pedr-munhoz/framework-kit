namespace Catalogue.Books;

public sealed record AddBookCommand(string Title, decimal Price, int Year);

public sealed class AddBook(CatalogueDbContext db, PublicationYearRule yearRule)
{
    public async Task<AddBookResult> Handle(AddBookCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Title))
            return AddBookResult.Rejected("Title is required");
        if (cmd.Price <= 0)
            return AddBookResult.Rejected("Price must be greater than zero");
        if (decimal.Round(cmd.Price, 2) != cmd.Price)
            return AddBookResult.Rejected("Price can have at most two decimals");
        if (!yearRule.Allows(cmd.Year))
            return AddBookResult.Rejected(PublicationYearRule.FutureYearMessage);

        var book = new Book(Guid.NewGuid(), cmd.Title, cmd.Price, cmd.Year);
        db.Books.Add(book);
        await db.SaveChangesAsync(ct);
        return AddBookResult.Added(book.Id);
    }
}
