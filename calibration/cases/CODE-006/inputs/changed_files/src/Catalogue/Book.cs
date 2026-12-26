namespace Catalogue;

public sealed record Book(Guid Id, string Title, string? Subtitle, decimal Price, int Year);
