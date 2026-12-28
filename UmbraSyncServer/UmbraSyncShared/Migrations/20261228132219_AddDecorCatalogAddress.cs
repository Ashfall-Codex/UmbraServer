using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MareSynchronosServer.Migrations
{
    /// <inheritdoc />
    public partial class AddDecorCatalogAddress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "anchor_division",
                table: "decor_catalog_entries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "anchor_ward",
                table: "decor_catalog_entries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "anchor_world",
                table: "decor_catalog_entries",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "anchor_division",
                table: "decor_catalog_entries");

            migrationBuilder.DropColumn(
                name: "anchor_ward",
                table: "decor_catalog_entries");

            migrationBuilder.DropColumn(
                name: "anchor_world",
                table: "decor_catalog_entries");
        }
    }
}
