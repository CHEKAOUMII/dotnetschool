using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0039_DirectorLicenseSessionBinding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite mirror of PostgreSQL 0011 (director personal license,
            // unit 02): the personally-managed-director indicators on the
            // local directeur account. Existing rows keep the defaults
            // (null permanent identity, not personally managed); no identity
            // is backfilled onto rows that predate the conversion. The
            // assignment binding columns on server_sessions are a
            // PostgreSQL-server operational concern and have no SQLite
            // counterpart. The suspension ledger mirrors the PostgreSQL
            // table so cutoff suspensions stay distinct from earlier
            // revocations (previous_status); SQLite cannot add the check
            // constraints in place, so they are documented here and enforced
            // by the PostgreSQL schema in production.
            migrationBuilder.AddColumn<Guid>(
                name: "director_account_id",
                table: "users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_personally_managed_director",
                table: "users",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS ix_users_director_account_id
                    ON users (director_account_id) WHERE director_account_id IS NOT NULL;

                CREATE TABLE IF NOT EXISTS office_binding_suspensions (
                    binding_id TEXT NOT NULL,
                    assignment_id TEXT NOT NULL,
                    assignment_version INTEGER NOT NULL,
                    suspended_at_utc TEXT NOT NULL,
                    suspension_reason TEXT NOT NULL DEFAULT 'assignment-ended',
                    previous_status TEXT NOT NULL
                        CHECK (previous_status IN ('Active', 'Revoked')),
                    reapproved_at_utc TEXT NULL,
                    reapproved_by_user_id INTEGER NULL,
                    reapproved_assignment_id TEXT NULL,
                    PRIMARY KEY (binding_id, assignment_id),
                    CHECK (assignment_version >= 1),
                    CHECK (binding_id <> '00000000-0000-0000-0000-000000000000'
                           AND assignment_id <> '00000000-0000-0000-0000-000000000000'),
                    CHECK (length(trim(suspension_reason)) > 0),
                    CHECK ((reapproved_at_utc IS NULL AND reapproved_by_user_id IS NULL AND reapproved_assignment_id IS NULL)
                           OR (reapproved_at_utc IS NOT NULL AND reapproved_by_user_id IS NOT NULL AND reapproved_assignment_id IS NOT NULL))
                );

                CREATE INDEX IF NOT EXISTS ix_office_binding_suspensions_assignment
                    ON office_binding_suspensions (assignment_id);
                CREATE INDEX IF NOT EXISTS ix_office_binding_suspensions_pending
                    ON office_binding_suspensions (binding_id) WHERE reapproved_at_utc IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Suspension records are kept inert on downgrade (see the
            // PostgreSQL 0011 Down for the rationale).
            migrationBuilder.DropColumn(
                name: "is_personally_managed_director",
                table: "users");

            migrationBuilder.DropColumn(
                name: "director_account_id",
                table: "users");
        }
    }
}
