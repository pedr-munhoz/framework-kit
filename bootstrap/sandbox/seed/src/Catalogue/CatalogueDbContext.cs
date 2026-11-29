using Microsoft.EntityFrameworkCore;

namespace Catalogue;

public sealed class CatalogueDbContext(DbContextOptions<CatalogueDbContext> options) : DbContext(options)
{
    public DbSet<Book> Books => Set<Book>();
}
