using Catalogue;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<CatalogueDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Catalogue")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AddBook>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<CatalogueDbContext>().Database.Migrate();
}

app.MapBookEndpoints();

app.Run();
