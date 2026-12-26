using Catalogue.Books;
using Xunit;

namespace Catalogue.Tests.Books;

public class SearchBooksTests(CatalogueFixture fixture) : IClassFixture<CatalogueFixture>
{
    [Fact]
    public async Task Finds_titles_containing_the_term_in_any_case()
    {
        await fixture.ResetWith("Dune", "Dune Messiah", "Emma");

        var found = await new SearchBooks(fixture.Db).Handle("dune", CancellationToken.None);

        Assert.Equal(["Dune", "Dune Messiah"], found.Select(b => b.Title));
    }

    [Fact]
    public async Task A_blank_term_finds_nothing()
    {
        await fixture.ResetWith("Dune");

        Assert.Empty(await new SearchBooks(fixture.Db).Handle("  ", CancellationToken.None));
    }
}
