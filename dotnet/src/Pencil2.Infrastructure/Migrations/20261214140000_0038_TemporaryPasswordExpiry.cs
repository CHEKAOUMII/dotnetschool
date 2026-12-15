using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0038_TemporaryPasswordExpiry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite mirror of PostgreSQL 0010 (spec 3.2 step 6, T30): a nullable
            // UTC text expiry for must-change credentials, stamped 72 hours ahead
            // at creation/reset and cleared when the mandatory change completes.
            migrationBuilder.AddColumn<string>(
                name: "temporary_password_expires_at_utc",
                table: "users",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "temporary_password_expires_at_utc",
                table: "users");
        }
    }
}
