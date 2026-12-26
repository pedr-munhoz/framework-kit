namespace Catalogue.Books;

public sealed record AddBookCommand(string Title, decimal Price, int Year);

public sealed class AddBook(IBookRepository books)
{
    public async Task<AddBookResult> Handle(AddBookCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Title))
            return AddBookResult.Rejected("Title is required");
        if (cmd.Price <= 0)
            return AddBookResult.Rejected("Price must be greater than zero");

        var book = new Book(Guid.NewGuid(), cmd.Title, cmd.Price, cmd.Year);
        await books.Add(book, ct);
        return AddBookResult.Added(book.Id);
    }
}
