using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MareSynchronosServer.Migrations
{
    /// <inheritdoc />
    public partial class AddSharePlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "place_id",
                table: "stage_shares",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "place_id",
                table: "housing_shares",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "place_id",
                table: "housing_scenarios",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "share_places",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_uid = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    furniture_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    npc_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    decor_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    audience = table.Column<int>(type: "integer", nullable: false),
                    server_id = table.Column<long>(type: "bigint", nullable: false),
                    map_id = table.Column<long>(type: "bigint", nullable: false),
                    territory_id = table.Column<long>(type: "bigint", nullable: false),
                    division_id = table.Column<long>(type: "bigint", nullable: false),
                    ward_id = table.Column<long>(type: "bigint", nullable: false),
                    house_id = table.Column<long>(type: "bigint", nullable: false),
                    room_id = table.Column<long>(type: "bigint", nullable: false),
                    has_stage_location = table.Column<bool>(type: "boolean", nullable: false),
                    stage_world_id = table.Column<long>(type: "bigint", nullable: false),
                    stage_territory_id = table.Column<int>(type: "integer", nullable: false),
                    stage_ward_id = table.Column<int>(type: "integer", nullable: false),
                    stage_division_id = table.Column<int>(type: "integer", nullable: false),
                    stage_house_id = table.Column<int>(type: "integer", nullable: false),
                    stage_room_id = table.Column<int>(type: "integer", nullable: false),
                    created_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_share_places", x => x.id);
                    table.ForeignKey(
                        name: "fk_share_places_users_owner_uid",
                        column: x => x.owner_uid,
                        principalTable: "users",
                        principalColumn: "uid",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "share_place_allowed_groups",
                columns: table => new
                {
                    place_id = table.Column<Guid>(type: "uuid", nullable: false),
                    allowed_group_gid = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_share_place_allowed_groups", x => new { x.place_id, x.allowed_group_gid });
                    table.ForeignKey(
                        name: "fk_share_place_allowed_groups_share_places_place_id",
                        column: x => x.place_id,
                        principalTable: "share_places",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "share_place_allowed_users",
                columns: table => new
                {
                    place_id = table.Column<Guid>(type: "uuid", nullable: false),
                    allowed_individual_uid = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_share_place_allowed_users", x => new { x.place_id, x.allowed_individual_uid });
                    table.ForeignKey(
                        name: "fk_share_place_allowed_users_share_places_place_id",
                        column: x => x.place_id,
                        principalTable: "share_places",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stage_shares_place_id",
                table: "stage_shares",
                column: "place_id");

            migrationBuilder.CreateIndex(
                name: "ix_housing_shares_place_id",
                table: "housing_shares",
                column: "place_id");

            migrationBuilder.CreateIndex(
                name: "ix_housing_scenarios_place_id",
                table: "housing_scenarios",
                column: "place_id");

            migrationBuilder.CreateIndex(
                name: "ix_share_place_allowed_groups_allowed_group_gid",
                table: "share_place_allowed_groups",
                column: "allowed_group_gid");

            migrationBuilder.CreateIndex(
                name: "ix_share_place_allowed_users_allowed_individual_uid",
                table: "share_place_allowed_users",
                column: "allowed_individual_uid");

            migrationBuilder.CreateIndex(
                name: "ix_share_places_owner_uid",
                table: "share_places",
                column: "owner_uid");

            migrationBuilder.AddForeignKey(
                name: "fk_housing_scenarios_share_places_place_id",
                table: "housing_scenarios",
                column: "place_id",
                principalTable: "share_places",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_housing_shares_share_places_place_id",
                table: "housing_shares",
                column: "place_id",
                principalTable: "share_places",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_stage_shares_share_places_place_id",
                table: "stage_shares",
                column: "place_id",
                principalTable: "share_places",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_housing_scenarios_share_places_place_id",
                table: "housing_scenarios");

            migrationBuilder.DropForeignKey(
                name: "fk_housing_shares_share_places_place_id",
                table: "housing_shares");

            migrationBuilder.DropForeignKey(
                name: "fk_stage_shares_share_places_place_id",
                table: "stage_shares");

            migrationBuilder.DropTable(
                name: "share_place_allowed_groups");

            migrationBuilder.DropTable(
                name: "share_place_allowed_users");

            migrationBuilder.DropTable(
                name: "share_places");

            migrationBuilder.DropIndex(
                name: "ix_stage_shares_place_id",
                table: "stage_shares");

            migrationBuilder.DropIndex(
                name: "ix_housing_shares_place_id",
                table: "housing_shares");

            migrationBuilder.DropIndex(
                name: "ix_housing_scenarios_place_id",
                table: "housing_scenarios");

            migrationBuilder.DropColumn(
                name: "place_id",
                table: "stage_shares");

            migrationBuilder.DropColumn(
                name: "place_id",
                table: "housing_shares");

            migrationBuilder.DropColumn(
                name: "place_id",
                table: "housing_scenarios");
        }
    }
}
