using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0007_FourSchoolRoles : Migration
    {
        // Match String.Trim() for account identifiers, including tabs and nonbreaking spaces.
        private const string TrimCharactersSql = """U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000'""";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Read-only validation first, on the pre-0007 columns only. Raising here
            // aborts the migration transaction, so a rejected populated upgrade leaves
            // users, schema additions and migration history unchanged. An empty users
            // table passes so a fresh database can migrate before its first Directeur
            // is provisioned. Counts only: no role or identifier values are reported.
            migrationBuilder.Sql($$"""
                DO $preflight$
                DECLARE
                    total_users bigint;
                    unknown_roles bigint;
                    blank_usernames bigint;
                    identifier_collisions bigint;
                    active_directeurs bigint;
                BEGIN
                    SELECT count(*) INTO total_users FROM public.users;
                    IF total_users > 0 THEN
                        SELECT count(*) INTO unknown_roles
                        FROM public.users
                        WHERE role IS NULL
                           OR lower(btrim(role, {{TrimCharactersSql}})) NOT IN (
                                'admin', 'principal', 'director', 'staff', 'directeur',
                                'supervisor', 'censeur',
                                'external-guardian', 'internal-guardian', 'surveillant',
                                'educational-specialist', 'social-specialist', 'specialiste',
                                'teacher', 'admin-assistant', 'viewer');
                        IF unknown_roles > 0 THEN
                            RAISE EXCEPTION 'Four-school-roles migration preflight failed: % account(s) have an unknown stored role. Resolve them and retry; no changes were applied.', unknown_roles
                                USING ERRCODE = 'P0001';
                        END IF;

                        SELECT count(*) INTO blank_usernames
                        FROM public.users
                        WHERE btrim(name, {{TrimCharactersSql}}) = '';
                        IF blank_usernames > 0 THEN
                            RAISE EXCEPTION 'Four-school-roles migration preflight failed: % account(s) have a blank username. Resolve them and retry; no changes were applied.', blank_usernames
                                USING ERRCODE = 'P0001';
                        END IF;

                        WITH normalized AS (
                            SELECT id,
                                   btrim(name, {{TrimCharactersSql}}) COLLATE pencil2_nocase AS username_key,
                                   CASE WHEN email IS NULL OR btrim(email, {{TrimCharactersSql}}) = '' THEN NULL
                                        ELSE btrim(email, {{TrimCharactersSql}}) END COLLATE pencil2_nocase AS email_key
                            FROM public.users
                        )
                        SELECT count(*) INTO identifier_collisions
                        FROM normalized a
                        JOIN normalized b ON a.id < b.id
                        WHERE a.username_key = b.username_key
                           OR (a.email_key IS NOT NULL AND a.email_key = b.email_key)
                           OR (a.email_key IS NOT NULL AND a.email_key = b.username_key)
                           OR (b.email_key IS NOT NULL AND b.email_key = a.username_key);
                        IF identifier_collisions > 0 THEN
                            RAISE EXCEPTION 'Four-school-roles migration preflight failed: % account pair(s) share a sign-in identifier after trimming and case-folding. Resolve the collisions and retry; no changes were applied.', identifier_collisions
                                USING ERRCODE = 'P0001';
                        END IF;

                        SELECT count(*) INTO active_directeurs
                        FROM public.users
                        WHERE lower(btrim(role, {{TrimCharactersSql}})) IN ('admin', 'principal', 'director', 'staff', 'directeur')
                          AND NOT disabled;
                        IF active_directeurs = 0 THEN
                            RAISE EXCEPTION 'Four-school-roles migration preflight failed: a populated database would have no active Directeur after role mapping. Restore an active Directeur account and retry; no changes were applied.'
                                USING ERRCODE = 'P0001';
                        END IF;
                    END IF;
                END
                $preflight$;
                """);

            migrationBuilder.AddColumn<string>(
                name: "full_name",
                table: "users",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "revision",
                table: "users",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            // Normalize identifiers, backfill the display name from the username,
            // force retired placeholder accounts disabled, then rewrite roles. IDs,
            // password hashes, password-change flags and audit history are untouched.
            // page_role_access and user_cycle_access stay as inert history.
            migrationBuilder.Sql($$"""
                UPDATE public.users SET name = btrim(name, {{TrimCharactersSql}});
                UPDATE public.users SET email = NULLIF(btrim(email, {{TrimCharactersSql}}), '');
                UPDATE public.users SET full_name = btrim(name, {{TrimCharactersSql}});
                UPDATE public.users SET disabled = TRUE
                WHERE lower(btrim(role, {{TrimCharactersSql}})) IN ('teacher', 'admin-assistant', 'viewer');
                UPDATE public.users SET role = CASE lower(btrim(role, {{TrimCharactersSql}}))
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
                    ELSE role
                END;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_users_role",
                table: "users",
                sql: "role IN ('directeur', 'censeur', 'surveillant', 'specialiste')");

            // Cutover invalidates every pre-existing server session: bump each
            // account's minimum valid generation past every issued generation
            // (the same CASE as DbOpaqueSessionStore.BumpMinValidGenerationAsync),
            // create generation rows for accounts that never had one, and delete
            // all session rows. Guarded so a database without the 0006 operational
            // tables still migrates; published rule packages are not touched.
            migrationBuilder.Sql("""
                DO $invalidate$
                BEGIN
                    IF to_regclass('public.server_user_session_generations') IS NOT NULL THEN
                        EXECUTE $upd$
                            UPDATE public.server_user_session_generations
                            SET latest_generation = latest_generation + 1,
                                min_valid_generation = CASE
                                    WHEN min_valid_generation > latest_generation + 2
                                    THEN min_valid_generation
                                    ELSE latest_generation + 2
                                END,
                                updated_at_utc = to_char(
                                    clock_timestamp() AT TIME ZONE 'UTC',
                                    'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"')
                        $upd$;
                        EXECUTE $ins$
                            INSERT INTO public.server_user_session_generations
                                (user_id, latest_generation, min_valid_generation, updated_at_utc)
                            SELECT u.id, 1, 2, to_char(
                                clock_timestamp() AT TIME ZONE 'UTC',
                                'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"')
                            FROM public.users u
                            WHERE NOT EXISTS (
                                SELECT 1 FROM public.server_user_session_generations g
                                WHERE g.user_id = u.id)
                            ON CONFLICT (user_id) DO NOTHING
                        $ins$;
                    END IF;
                    IF to_regclass('public.server_sessions') IS NOT NULL THEN
                        EXECUTE 'DELETE FROM public.server_sessions';
                    END IF;
                END
                $invalidate$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Irreversible by design: merged roles (e.g. both guardians becoming
            // surveillant) and cleared sessions cannot be reconstructed. Downgrading
            // only drops the new constraint and columns; restore the verified
            // pre-upgrade backup to recover the original roles and sessions.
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
