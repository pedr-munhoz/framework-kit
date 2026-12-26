using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Catalogue.Migrations;

[DbContext(typeof(CatalogueDbContext))]
partial class CatalogueDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity("Catalogue.Book", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<decimal>("Price").HasColumnType("numeric");
            b.Property<string>("Subtitle").HasColumnType("text");
            b.Property<string>("Title").IsRequired().HasColumnType("text");
            b.Property<int>("Year").HasColumnType("integer");
            b.HasKey("Id");
            b.ToTable("Books");
        });
    }
}
