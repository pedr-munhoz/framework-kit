using Microsoft.EntityFrameworkCore;

namespace Catalogue.Books;

public sealed record EditBookCommand(string Title, decimal Price);

public sealed class EditBook(CatalogueDbContext db)
{
    /// <summary>Returns the reason for a rejection, or null when the book was changed.</summary>
    public async Task<string?> Handle(Guid id, EditBookCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Title))
            return "Title is required";

        // R2 (price) and R3 (unknown book) are still to come.
        await db.Books.Where(b => b.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(b => b.Title, cmd.Title).SetProperty(b => b.Price, cmd.Price), ct);
        return null;
    }
}
