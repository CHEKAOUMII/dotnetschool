using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0009_TenantAuthSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Multi-school session binding (wave 3, batch 05): sessions issued for a
            // tenant carry its registry identity and access generation so a raised
            // generation revokes them on the next request. Both columns stay nullable
            // so single-school rows keep their historical (unbound) shape. The
            // password-change reference table holds one-use, short-lived references
            // bound to one tenant and account.
            migrationBuilder.Sql("""
                ALTER TABLE public.server_sessions
                    ADD COLUMN IF NOT EXISTS tenant_id uuid NULL,
                    ADD COLUMN IF NOT EXISTS access_generation bigint NULL;

                CREATE TABLE IF NOT EXISTS public.server_password_change_references (
                    reference_hash TEXT PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    user_id BIGINT NOT NULL,
                    created_at_utc TEXT NOT NULL,
                    expires_at_utc TEXT NOT NULL,
                    consumed_at_utc TEXT NULL
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Downgrade relinquishes the binding columns and reference rows are kept
            // inert; dropping them would destroy live one-use references.
            migrationBuilder.Sql("""
                ALTER TABLE public.server_sessions
                    DROP COLUMN IF EXISTS tenant_id,
                    DROP COLUMN IF EXISTS access_generation;
                """);
        }
    }
}
