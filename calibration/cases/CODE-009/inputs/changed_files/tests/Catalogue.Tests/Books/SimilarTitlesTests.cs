using Catalogue.Books;
using Xunit;

namespace Catalogue.Tests.Books;

public class SimilarTitlesTests
{
    [Theory]
    [InlineData("Dom Casmuro", "Dom Casmurro", true)]
    [InlineData("DOM CASMURRO", "Dom Casmurro", true)]
    [InlineData("abcdefghij", "abcdefghix", true)]    // score 90
    [InlineData("abcdefghi", "abcdefghx", false)]     // score 89
    [InlineData("Dune", "Emma", false)]
    public void Finds_titles_that_score_at_least_90(string title, string existing, bool found)
    {
        Assert.Equal(found ? [existing] : [], SimilarTitles.Find(title, [existing]));
    }

    [Fact]
    public void Keeps_the_order_of_the_existing_titles()
    {
        Assert.Equal(["Dom Casmuro", "Dom Casmurro"],
            SimilarTitles.Find("Dom Casmurro", ["Dom Casmuro", "Emma", "Dom Casmurro"]));
    }
}
