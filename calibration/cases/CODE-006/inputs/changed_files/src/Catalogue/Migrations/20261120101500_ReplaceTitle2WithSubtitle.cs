using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalogue.Migrations;

[DbContext(typeof(CatalogueDbContext))]
[Migration("20261120101500_ReplaceTitle2WithSubtitle")]
public partial class ReplaceTitle2WithSubtitle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Subtitle", table: "Books", type: "text", nullable: true);
        migrationBuilder.Sql("UPDATE \"Books\" SET \"Subtitle\" = \"Title2\"");
        migrationBuilder.DropColumn(name: "Title2", table: "Books");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Title2", table: "Books", type: "text", nullable: true);
        migrationBuilder.Sql("UPDATE \"Books\" SET \"Title2\" = \"Subtitle\"");
        migrationBuilder.DropColumn(name: "Subtitle", table: "Books");
    }
}
