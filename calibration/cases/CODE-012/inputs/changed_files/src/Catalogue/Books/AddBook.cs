namespace Catalogue.Books;

public sealed record AddBookCommand(string Title, decimal Price, int Year);

public sealed class AddBook(CatalogueDbContext db, PublicationYearRule yearRule)
{
    public async Task<AddBookResult> Handle(AddBookCommand cmd, CancellationToken ct)
    {
        if (FindError(cmd) is { } error)
            return AddBookResult.Rejected(error);

        var book = new Book(Guid.NewGuid(), cmd.Title, cmd.Price, cmd.Year);
        db.Books.Add(book);
        await db.SaveChangesAsync(ct);
        return AddBookResult.Added(book.Id);
    }

    private string? FindError(AddBookCommand cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd.Title))
            return "Title is required";
        if (cmd.Price <= 0)
            return "Price must be greater than zero";
        if (decimal.Round(cmd.Price, 2) != cmd.Price)
            return "Price can have at most two decimals";
        if (!yearRule.Allows(cmd.Year))
            return PublicationYearRule.FutureYearMessage;

        return null;
    }
}
