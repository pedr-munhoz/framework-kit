using Catalogue.Books;

namespace Catalogue.Api.Books;

public static class BookEndpoints
{
    public static IServiceCollection AddBooks(this IServiceCollection services) => services
        .AddScoped<AddBook>()
        .AddScoped<EditBook>();

    public static void MapBookEndpoints(this WebApplication app)
    {
        app.MapPost("/books", async (AddBookCommand cmd, AddBook handler, CancellationToken ct) =>
        {
            var result = await handler.Handle(cmd, ct);
            return result.IsAdded
                ? Results.Created($"/books/{result.Id}", new { id = result.Id })
                : Results.UnprocessableEntity(new { error = result.Error });
        });

        app.MapPut("/books/{id:guid}", async (Guid id, EditBookCommand cmd, EditBook handler, CancellationToken ct) =>
        {
            var error = await handler.Handle(id, cmd, ct);
            return error is null ? Results.NoContent() : Results.UnprocessableEntity(new { error });
        });
    }
}
