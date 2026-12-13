using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0037_FourSchoolRoles : Migration
    {
        // Match String.Trim() for account identifiers, including tabs and nonbreaking spaces.
        private const string TrimCharactersSql = """char(9, 10, 11, 12, 13, 32, 133, 160, 5760, 8192, 8193, 8194, 8195, 8196, 8197, 8198, 8199, 8200, 8201, 8202, 8232, 8233, 8239, 8287, 12288)""";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Read-only validation first, on the pre-0037 columns only, following the
            // temp-table guard pattern of SchemaIntegrityMigrationPreflight. Raising
            // ABORT aborts the migration transaction, so a rejected populated upgrade
            // leaves users and migration history unchanged. An empty users table
            // passes so a fresh test database can migrate before seeding. Counts
            // only: no role or identifier values are reported. SQLite test databases
            // have no PostgreSQL operational tables, so no session rows are touched.
            migrationBuilder.Sql($$"""
                DROP TRIGGER IF EXISTS temp."_mig0037_account_preflight_guard";
                DROP TABLE IF EXISTS temp."_mig0037_account_preflight";

                CREATE TEMP TABLE "_mig0037_account_preflight" (
                    "total_users" INTEGER NOT NULL,
                    "unknown_roles" INTEGER NOT NULL,
                    "blank_usernames" INTEGER NOT NULL,
                    "identifier_collisions" INTEGER NOT NULL,
                    "active_directeurs" INTEGER NOT NULL
                );

                CREATE TEMP TRIGGER "_mig0037_account_preflight_guard"
                BEFORE INSERT ON "_mig0037_account_preflight"
                BEGIN
                    SELECT CASE
                        WHEN NEW."unknown_roles" > 0 THEN
                            RAISE(ABORT, 'migration_0037_preflight: accounts have an unknown stored role; resolve them and retry. No changes were applied.')
                        WHEN NEW."blank_usernames" > 0 THEN
                            RAISE(ABORT, 'migration_0037_preflight: accounts have a blank username; resolve them and retry. No changes were applied.')
                        WHEN NEW."identifier_collisions" > 0 THEN
                            RAISE(ABORT, 'migration_0037_preflight: account pairs share a sign-in identifier after trimming and case-folding; resolve the collisions and retry. No changes were applied.')
                        WHEN NEW."total_users" > 0 AND NEW."active_directeurs" = 0 THEN
                            RAISE(ABORT, 'migration_0037_preflight: a populated database would have no active Directeur after role mapping; restore an active Directeur account and retry. No changes were applied.')
                    END;
                END;

                INSERT INTO temp."_mig0037_account_preflight" (
                    "total_users", "unknown_roles", "blank_usernames",
                    "identifier_collisions", "active_directeurs")
                SELECT
                    (SELECT COUNT(*) FROM main."users"),
                    (SELECT COUNT(*) FROM main."users"
                     WHERE "role" IS NULL OR lower(trim("role", {{TrimCharactersSql}})) NOT IN (
                        'admin', 'principal', 'director', 'staff', 'directeur',
                        'supervisor', 'censeur',
                        'external-guardian', 'internal-guardian', 'surveillant',
                        'educational-specialist', 'social-specialist', 'specialiste',
                        'teacher', 'admin-assistant', 'viewer')),
                    (SELECT COUNT(*) FROM main."users" WHERE trim("name", {{TrimCharactersSql}}) = ''),
                    (SELECT COUNT(*)
                     FROM (SELECT "id", lower(trim("name", {{TrimCharactersSql}})) AS "username_key",
                                  CASE WHEN "email" IS NULL OR trim("email", {{TrimCharactersSql}}) = '' THEN NULL
                                       ELSE lower(trim("email", {{TrimCharactersSql}})) END AS "email_key"
                           FROM main."users") a
                     JOIN (SELECT "id", lower(trim("name", {{TrimCharactersSql}})) AS "username_key",
                                  CASE WHEN "email" IS NULL OR trim("email", {{TrimCharactersSql}}) = '' THEN NULL
                                       ELSE lower(trim("email", {{TrimCharactersSql}})) END AS "email_key"
                           FROM main."users") b ON a."id" < b."id"
                     WHERE a."username_key" = b."username_key"
                        OR (a."email_key" IS NOT NULL AND a."email_key" = b."email_key")
                        OR (a."email_key" IS NOT NULL AND a."email_key" = b."username_key")
                        OR (b."email_key" IS NOT NULL AND b."email_key" = a."username_key")),
                    (SELECT COUNT(*) FROM main."users"
                     WHERE lower(trim("role", {{TrimCharactersSql}})) IN ('admin', 'principal', 'director', 'staff', 'directeur')
                       AND "disabled" = 0);

                DROP TRIGGER IF EXISTS temp."_mig0037_account_preflight_guard";
                DROP TABLE IF EXISTS temp."_mig0037_account_preflight";
                """);

            migrationBuilder.AddColumn<string>(
                name: "full_name",
                table: "users",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "revision",
                table: "users",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            // Normalize identifiers, backfill the display name from the username,
            // force retired placeholder accounts disabled, then rewrite roles,
            // before the check constraint rebuilds the table. IDs, password hashes,
            // password-change flags and audit history are untouched.
            // page_role_access and user_cycle_access stay as inert history.
            migrationBuilder.Sql($$"""
                UPDATE "users" SET "name" = trim("name", {{TrimCharactersSql}});
                UPDATE "users" SET "email" = NULLIF(trim("email", {{TrimCharactersSql}}), '');
                UPDATE "users" SET "full_name" = trim("name", {{TrimCharactersSql}});
                UPDATE "users" SET "disabled" = 1
                WHERE lower(trim("role", {{TrimCharactersSql}})) IN ('teacher', 'admin-assistant', 'viewer');
                UPDATE "users" SET "role" = CASE lower(trim("role", {{TrimCharactersSql}}))
                    WHEN 'admin' THEN 'directeur'
                    WHEN 'principal' THEN 'directeur'
                    WHEN 'director' THEN 'directeur'
                    WHEN 'staff' THEN 'directeur'
                    WHEN 'supervisor' THEN 'censeur'
                    WHEN 'external-guardian' THEN 'surveillant'
                    WHEN 'internal-guardian' THEN 'surveillant'
                    WHEN 'educational-specialist' THEN 'specialiste'
                    WHEN 'social-specialist' THEN 'specialiste'
                    WHEN 'teacher' THEN 'specialiste'
                    WHEN 'admin-assistant' THEN 'specialiste'
                    WHEN 'viewer' THEN 'specialiste'
                    WHEN 'directeur' THEN 'directeur'
                    WHEN 'censeur' THEN 'censeur'
                    WHEN 'surveillant' THEN 'surveillant'
                    WHEN 'specialiste' THEN 'specialiste'
                    ELSE "role"
                END;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_users_role",
                table: "users",
                sql: "role IN ('directeur', 'censeur', 'surveillant', 'specialiste')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Irreversible by design: merged roles (e.g. both guardians becoming
            // surveillant) cannot be reconstructed. Downgrading only drops the
            // constraint and the new columns; restore a backup to recover the
            // original roles.
            migrationBuilder.DropCheckConstraint(
                name: "CK_users_role",
                table: "users");

            migrationBuilder.DropColumn(
                name: "full_name",
                table: "users");

            migrationBuilder.DropColumn(
                name: "revision",
                table: "users");
        }
    }
}
