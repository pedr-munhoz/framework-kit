using Catalogue.Books;
using Xunit;

namespace Catalogue.Tests.Books;

public class ListBooksTests(CatalogueDbFixture fixture) : IClassFixture<CatalogueDbFixture>
{
    [Fact]
    public async Task Twenty_books_with_page_size_ten_make_two_pages()
    {
        await using var db = await fixture.WithBooks(20);

        var result = await new ListBooks(db).Handle(page: 1, pageSize: 10, CancellationToken.None);

        Assert.Equal(10, result.Items.Count);
        Assert.Equal(2, result.TotalPages);
    }

    [Fact]
    public async Task Last_page_holds_the_remaining_books()
    {
        await using var db = await fixture.WithBooks(25);

        var result = await new ListBooks(db).Handle(page: 3, pageSize: 10, CancellationToken.None);

        Assert.Equal(5, result.Items.Count);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    [InlineData(1, 51)]
    public async Task Rejects_out_of_range_paging(int page, int pageSize)
    {
        await using var db = await fixture.WithBooks(1);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => new ListBooks(db).Handle(page, pageSize, CancellationToken.None));
    }
}
