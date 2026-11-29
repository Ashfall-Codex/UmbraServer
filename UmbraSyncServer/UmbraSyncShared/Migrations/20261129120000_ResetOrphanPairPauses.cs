using MareSynchronosShared.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MareSynchronosServer.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(MareDbContext))]
    [Migration("20261129120000_ResetOrphanPairPauses")]
    public partial class ResetOrphanPairPauses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE user_permission_sets ups
                SET is_paused = false
                WHERE ups.is_paused
                  AND NOT EXISTS (
                      SELECT 1 FROM client_pairs cp
                      WHERE cp.user_uid = ups.user_uid AND cp.other_user_uid = ups.other_user_uid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
