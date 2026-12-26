using Catalogue.Books;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Catalogue.Tests.Books;

public class EditBookTests(CatalogueFixture fixture) : IClassFixture<CatalogueFixture>
{
    [Fact]
    public async Task Changes_the_title()
    {
        await fixture.ResetWith("Dune");
        var book = await fixture.Db.Books.AsNoTracking().SingleAsync();

        var error = await new EditBook(fixture.Db).Handle(book.Id, new("Dune Messiah", book.Price), CancellationToken.None);

        Assert.Null(error);
        Assert.Equal("Dune Messiah", (await fixture.Db.Books.AsNoTracking().SingleAsync()).Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_blank_title_is_rejected_and_changes_nothing(string title)
    {
        await fixture.ResetWith("Dune");
        var book = await fixture.Db.Books.AsNoTracking().SingleAsync();

        var error = await new EditBook(fixture.Db).Handle(book.Id, new(title, book.Price), CancellationToken.None);

        Assert.Equal("Title is required", error);
        Assert.Equal("Dune", (await fixture.Db.Books.AsNoTracking().SingleAsync()).Title);
    }
}
