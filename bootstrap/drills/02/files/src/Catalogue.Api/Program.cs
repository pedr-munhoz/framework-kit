using Catalogue;
using Catalogue.Books;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks()
    .AddDbContextCheck<CatalogueDbContext>(tags: ["ready"]);

builder.Services.AddDbContext<CatalogueDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Catalogue")));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AddBook>();
builder.Services.AddSingleton<PublicationYearRule>();

var app = builder.Build();

app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") });

app.MapPost("/books", async (AddBookCommand cmd, AddBook handler, CancellationToken ct) =>
{
    var result = await handler.Handle(cmd, ct);
    return result.IsAdded
        ? Results.Created($"/books/{result.Id}", new { id = result.Id })
        : Results.UnprocessableEntity(new { error = result.Error });
});

app.Run();
