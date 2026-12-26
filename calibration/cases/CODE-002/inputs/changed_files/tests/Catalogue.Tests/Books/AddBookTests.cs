using Catalogue.Books;
using NSubstitute;
using Xunit;

namespace Catalogue.Tests.Books;

public class AddBookTests
{
    private readonly IBookRepository _books = Substitute.For<IBookRepository>();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task A_price_that_is_not_positive_is_rejected(int price)
    {
        var result = await new AddBook(_books).Handle(new AddBookCommand("Dune", price, 1965), CancellationToken.None);

        Assert.Equal(AddBookResult.Rejected("Price must be greater than zero"), result);
        await _books.DidNotReceive().Add(Arg.Any<Book>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_book_without_a_title_is_rejected(string title)
    {
        var addBook = new AddBook(_books);

        await addBook.Handle(new AddBookCommand(title, 39.90m, 1965), CancellationToken.None);
        await addBook.Handle(new AddBookCommand("Dune", 39.90m, 1965), CancellationToken.None);

        await _books.Received().Add(Arg.Any<Book>(), Arg.Any<CancellationToken>());
    }
}
