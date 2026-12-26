using Catalogue.Books;
using Xunit;

namespace Catalogue.Tests.Books;

public class BookResponseTests
{
    [Theory]
    [InlineData("There and Back Again")]
    [InlineData(null)]
    public void Shows_the_subtitle_when_there_is_one(string? subtitle)
    {
        var book = new Book(Guid.NewGuid(), "The Hobbit", subtitle, 49.90m, 1937);

        Assert.Equal(subtitle, BookResponse.From(book).Subtitle);
    }
}
