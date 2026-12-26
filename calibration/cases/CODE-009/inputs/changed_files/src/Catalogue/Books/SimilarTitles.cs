using FuzzySharp;

namespace Catalogue.Books;

public static class SimilarTitles
{
    private const int MinimumScore = 90;

    /// <summary>The existing titles that are nearly the same as the new one, in their original order.</summary>
    public static IReadOnlyList<string> Find(string title, IEnumerable<string> existing) =>
        existing
            .Where(e => Fuzz.Ratio(title.ToLowerInvariant(), e.ToLowerInvariant()) >= MinimumScore)
            .ToList();
}
