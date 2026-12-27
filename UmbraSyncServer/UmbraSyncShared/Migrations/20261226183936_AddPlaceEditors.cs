using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MareSynchronosServer.Migrations
{
    /// <inheritdoc />
    public partial class AddPlaceEditors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "content_revision",
                table: "stage_shares",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "last_editor_uid",
                table: "stage_shares",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_editor_uid",
                table: "housing_scenarios",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "editors_can_edit_decors",
                table: "share_places",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "editors_can_edit_npcs",
                table: "share_places",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "share_place_allowed_editors",
                columns: table => new
                {
                    place_id = table.Column<Guid>(type: "uuid", nullable: false),
                    editor_uid = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_share_place_allowed_editors", x => new { x.place_id, x.editor_uid });
                    table.ForeignKey(
                        name: "fk_share_place_allowed_editors_share_places_place_id",
                        column: x => x.place_id,
                        principalTable: "share_places",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_share_place_allowed_editors_editor_uid",
                table: "share_place_allowed_editors",
                column: "editor_uid");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "share_place_allowed_editors");

            migrationBuilder.DropColumn(
                name: "content_revision",
                table: "stage_shares");

            migrationBuilder.DropColumn(
                name: "last_editor_uid",
                table: "stage_shares");

            migrationBuilder.DropColumn(
                name: "last_editor_uid",
                table: "housing_scenarios");

            migrationBuilder.DropColumn(
                name: "editors_can_edit_decors",
                table: "share_places");

            migrationBuilder.DropColumn(
                name: "editors_can_edit_npcs",
                table: "share_places");
        }
    }
}
