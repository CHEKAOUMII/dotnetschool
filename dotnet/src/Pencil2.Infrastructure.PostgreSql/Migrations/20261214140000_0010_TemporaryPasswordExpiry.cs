using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0010_TemporaryPasswordExpiry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Temporary-password expiry (spec 3.2 step 6, T30): account creation
            // and Directeur resets stamp this UTC instant 72 hours ahead, and
            // sign-in refuses a must-change credential once it has passed. The
            // column stays nullable so accounts issued before this recording
            // keep their historical (no recorded expiry) shape.
            migrationBuilder.Sql("""
                ALTER TABLE public.users
                    ADD COLUMN IF NOT EXISTS temporary_password_expires_at_utc TEXT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE public.users
                    DROP COLUMN IF EXISTS temporary_password_expires_at_utc;
                """);
        }
    }
}
