namespace Catalogue.Books;

public sealed record AddBookResult(bool IsAdded, Guid? Id, string? Error)
{
    public static AddBookResult Added(Guid id) => new(true, id, null);
    public static AddBookResult Rejected(string error) => new(false, null, error);
}
