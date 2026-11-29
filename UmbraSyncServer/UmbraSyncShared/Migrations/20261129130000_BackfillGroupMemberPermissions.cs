using MareSynchronosShared.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MareSynchronosServer.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(MareDbContext))]
    [Migration("20261129130000_BackfillGroupMemberPermissions")]
    public partial class BackfillGroupMemberPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO user_permission_sets (user_uid, other_user_uid, disable_animations, disable_sounds, disable_vfx, is_paused, sticky)
                SELECT DISTINCT a.group_user_uid, b.group_user_uid, false, false, false, false, false
                FROM group_pairs a
                JOIN group_pairs b ON a.group_gid = b.group_gid AND a.group_user_uid <> b.group_user_uid
                ON CONFLICT (user_uid, other_user_uid) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
