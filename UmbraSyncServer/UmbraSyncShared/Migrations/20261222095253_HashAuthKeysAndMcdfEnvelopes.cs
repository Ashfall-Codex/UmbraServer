using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MareSynchronosServer.Migrations
{
    /// <inheritdoc />
    public partial class HashAuthKeysAndMcdfEnvelopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "format",
                table: "mcdf_shares",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "key_fingerprint",
                table: "auth",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "mcdf_share_envelopes",
                columns: table => new
                {
                    share_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_uid = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    key_id = table.Column<byte[]>(type: "bytea", nullable: true),
                    data = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mcdf_share_envelopes", x => new { x.share_id, x.recipient_uid });
                    table.ForeignKey(
                        name: "fk_mcdf_share_envelopes_mcdf_shares_share_id",
                        column: x => x.share_id,
                        principalTable: "mcdf_shares",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_share_keys",
                columns: table => new
                {
                    user_uid = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    public_key = table.Column<byte[]>(type: "bytea", nullable: true),
                    updated_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_share_keys", x => x.user_uid);
                    table.ForeignKey(
                        name: "fk_user_share_keys_users_user_uid",
                        column: x => x.user_uid,
                        principalTable: "users",
                        principalColumn: "uid",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_mcdf_share_envelopes_recipient_uid",
                table: "mcdf_share_envelopes",
                column: "recipient_uid");

            migrationBuilder.Sql("""
                UPDATE auth SET
                    key_fingerprint = left(upper(encode(sha256(convert_to('umbra-key-fp:' || hashed_key, 'UTF8')), 'hex')), 16),
                    hashed_key = upper(encode(sha256(convert_to('umbra-auth-v2:' || hashed_key, 'UTF8')), 'hex'))
                WHERE key_fingerprint IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("HashAuthKeysAndMcdfEnvelopes est irréversible, restaurer la sauvegarde de la table auth.");
        }
    }
}
