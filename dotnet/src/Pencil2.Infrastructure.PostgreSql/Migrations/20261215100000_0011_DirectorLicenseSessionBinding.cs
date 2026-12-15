using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0011_DirectorLicenseSessionBinding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Director personal license (unit 02, contracts section 2):
            // 1. server_sessions gains the assignment binding issued with a
            //    school session (director assignment id + version). Both
            //    columns stay nullable and are never backfilled: rows issued
            //    before conversion keep the historical unbound shape and the
            //    runtime rejects them once a school is converted.
            // 2. users gains the personally-managed-director indicators: the
            //    permanent personal director identity linked to the local
            //    account and the flag that the local password no longer
            //    governs that account. Existing rows keep the defaults
            //    (null identity, not personally managed).
            // 3. office_binding_suspensions records, per office binding, the
            //    suspension caused by an assignment cutoff separately from
            //    any earlier revocation (previous_status), so a later
            //    re-approval can refuse to revive an office that was already
            //    disabled before the suspension.
            // Every statement is existence-guarded or IF NOT EXISTS so the
            // migration can be re-applied against adopted databases.
            migrationBuilder.Sql("""
                DO $sessions$
                BEGIN
                    IF to_regclass('public.server_sessions') IS NOT NULL THEN
                        EXECUTE 'ALTER TABLE public.server_sessions '
                            || 'ADD COLUMN IF NOT EXISTS assignment_id uuid NULL, '
                            || 'ADD COLUMN IF NOT EXISTS assignment_version bigint NULL';
                        EXECUTE 'ALTER TABLE public.server_sessions DROP CONSTRAINT IF EXISTS ck_server_sessions_assignment_pair';
                        EXECUTE 'ALTER TABLE public.server_sessions ADD CONSTRAINT ck_server_sessions_assignment_pair '
                            || 'CHECK ((assignment_id IS NULL) = (assignment_version IS NULL))';
                        EXECUTE 'ALTER TABLE public.server_sessions DROP CONSTRAINT IF EXISTS ck_server_sessions_assignment_version';
                        EXECUTE 'ALTER TABLE public.server_sessions ADD CONSTRAINT ck_server_sessions_assignment_version '
                            || 'CHECK ((assignment_version IS NULL OR assignment_version >= 1) '
                            || 'AND (assignment_id IS NULL OR assignment_id <> ''00000000-0000-0000-0000-000000000000''))';
                        EXECUTE 'CREATE INDEX IF NOT EXISTS ix_server_sessions_assignment '
                            || 'ON public.server_sessions (assignment_id) WHERE assignment_id IS NOT NULL';
                    END IF;
                END
                $sessions$;

                ALTER TABLE public.users
                    ADD COLUMN IF NOT EXISTS director_account_id uuid NULL,
                    ADD COLUMN IF NOT EXISTS is_personally_managed_director boolean NOT NULL DEFAULT false;

                -- Preserve the mixed-case constraint names used by EF and the migration catalog.
                ALTER TABLE public.users DROP CONSTRAINT IF EXISTS "CK_users_director_account_id";
                ALTER TABLE public.users ADD CONSTRAINT "CK_users_director_account_id"
                    CHECK (director_account_id IS NULL OR director_account_id <> '00000000-0000-0000-0000-000000000000');

                ALTER TABLE public.users DROP CONSTRAINT IF EXISTS "CK_users_personally_managed_director";
                ALTER TABLE public.users ADD CONSTRAINT "CK_users_personally_managed_director"
                    CHECK (NOT is_personally_managed_director OR (role = 'directeur' AND director_account_id IS NOT NULL));

                CREATE INDEX IF NOT EXISTS ix_users_director_account_id
                    ON public.users (director_account_id) WHERE director_account_id IS NOT NULL;

                CREATE TABLE IF NOT EXISTS public.office_binding_suspensions (
                    binding_id uuid NOT NULL,
                    assignment_id uuid NOT NULL,
                    assignment_version bigint NOT NULL,
                    suspended_at_utc timestamptz NOT NULL DEFAULT now(),
                    suspension_reason text NOT NULL DEFAULT 'assignment-ended',
                    previous_status text NOT NULL,
                    reapproved_at_utc timestamptz NULL,
                    reapproved_by_user_id bigint NULL,
                    reapproved_assignment_id uuid NULL,
                    PRIMARY KEY (binding_id, assignment_id),
                    CONSTRAINT ck_office_binding_suspensions_assignment_version
                        CHECK (assignment_version >= 1),
                    CONSTRAINT ck_office_binding_suspensions_ids
                        CHECK (binding_id <> '00000000-0000-0000-0000-000000000000'
                               AND assignment_id <> '00000000-0000-0000-0000-000000000000'),
                    CONSTRAINT ck_office_binding_suspensions_reason
                        CHECK (btrim(suspension_reason) <> ''),
                    CONSTRAINT ck_office_binding_suspensions_previous_status
                        CHECK (previous_status IN ('Active', 'Revoked')),
                    CONSTRAINT ck_office_binding_suspensions_reapprove_pair
                        CHECK ((reapproved_at_utc IS NULL AND reapproved_by_user_id IS NULL AND reapproved_assignment_id IS NULL)
                               OR (reapproved_at_utc IS NOT NULL AND reapproved_by_user_id IS NOT NULL AND reapproved_assignment_id IS NOT NULL)),
                    CONSTRAINT ck_office_binding_suspensions_reapprove_ids
                        CHECK ((reapproved_by_user_id IS NULL OR reapproved_by_user_id >= 1)
                               AND (reapproved_assignment_id IS NULL OR reapproved_assignment_id <> '00000000-0000-0000-0000-000000000000'))
                );

                CREATE INDEX IF NOT EXISTS ix_office_binding_suspensions_assignment
                    ON public.office_binding_suspensions (assignment_id);
                CREATE INDEX IF NOT EXISTS ix_office_binding_suspensions_pending
                    ON public.office_binding_suspensions (binding_id) WHERE reapproved_at_utc IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Downgrade relinquishes the binding/indicator columns. The
            // suspension records are kept inert (like the password-change
            // references in 0009): dropping them would destroy the only
            // evidence separating a cutoff suspension from an earlier
            // revocation.
            migrationBuilder.Sql("""
                DO $sessions$
                BEGIN
                    IF to_regclass('public.server_sessions') IS NOT NULL THEN
                        EXECUTE 'DROP INDEX IF EXISTS public.ix_server_sessions_assignment';
                        EXECUTE 'ALTER TABLE public.server_sessions DROP CONSTRAINT IF EXISTS ck_server_sessions_assignment_pair';
                        EXECUTE 'ALTER TABLE public.server_sessions DROP CONSTRAINT IF EXISTS ck_server_sessions_assignment_version';
                        EXECUTE 'ALTER TABLE public.server_sessions DROP COLUMN IF EXISTS assignment_id, DROP COLUMN IF EXISTS assignment_version';
                    END IF;
                END
                $sessions$;

                DROP INDEX IF EXISTS public.ix_users_director_account_id;
                ALTER TABLE public.users DROP CONSTRAINT IF EXISTS "CK_users_personally_managed_director";
                ALTER TABLE public.users DROP CONSTRAINT IF EXISTS "CK_users_director_account_id";
                ALTER TABLE public.users
                    DROP COLUMN IF EXISTS is_personally_managed_director,
                    DROP COLUMN IF EXISTS director_account_id;
                """);
        }
    }
}
