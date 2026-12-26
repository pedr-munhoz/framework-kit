using Catalogue;
using Catalogue.Api.Books;
using Catalogue.Books;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<CatalogueDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Catalogue")));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AddBook>();
builder.Services.AddSingleton<PublicationYearRule>();

var app = builder.Build();

app.MapBookEndpoints();

app.Run();
