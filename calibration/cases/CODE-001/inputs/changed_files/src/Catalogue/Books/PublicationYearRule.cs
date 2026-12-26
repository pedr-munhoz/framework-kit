namespace Catalogue.Books;

// "Today" is evaluated in UTC, as resolved on the Example Map (CAT-12, Q3).
public sealed class PublicationYearRule(TimeProvider clock)
{
    public const string FutureYearMessage = "Publication year cannot be in the future";

    public bool Allows(int year)
    {
        var nextYear = clock.GetUtcNow().Year + 1;
        var isInTheFuture = year > nextYear;
        return !isInTheFuture;
    }
}
