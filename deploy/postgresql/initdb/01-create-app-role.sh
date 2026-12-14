#!/usr/bin/env bash
# Runs once during initial PostgreSQL cluster bootstrap (/docker-entrypoint-initdb.d).
# Creates a dedicated least-privilege non-superuser runtime role for Pencil2.Server so
# the application never connects using cluster superuser credentials.
# PUBLIC is revoked on the database (including CONNECT) before the runtime
# CONNECT grant, and protected objects (public.audit_log, the migration
# history, school_identity.identity) are carved back out of the broad
# public-table grant below by scripts/harden-postgresql.sh at runtime.
set -euo pipefail

: "${POSTGRES_DB:?POSTGRES_DB must be set}"
: "${POSTGRES_USER:?POSTGRES_USER must be set}"
: "${POSTGRES_APP_USER:?POSTGRES_APP_USER must be set}"
: "${POSTGRES_APP_PASSWORD:?POSTGRES_APP_PASSWORD must be set}"
if [[ "${POSTGRES_APP_USER}" == "${POSTGRES_USER}" ]]; then
    echo "ERROR: POSTGRES_APP_USER must be different from POSTGRES_USER." >&2
    exit 1
fi
POSTGRES_APP_CONNECTION_LIMIT="${POSTGRES_APP_CONNECTION_LIMIT:-40}"

if [[ ! "${POSTGRES_APP_CONNECTION_LIMIT}" =~ ^[1-9][0-9]*$ ]]; then
    echo "ERROR: POSTGRES_APP_CONNECTION_LIMIT must be a positive integer." >&2
    exit 1
fi

psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER}" --dbname "${POSTGRES_DB}" \
    -v app_user="${POSTGRES_APP_USER}" \
    -v app_password="${POSTGRES_APP_PASSWORD}" \
    -v app_connection_limit="${POSTGRES_APP_CONNECTION_LIMIT}" \
    -v app_db="${POSTGRES_DB}" \
    -v owner_role="${POSTGRES_USER}" <<'EOSQL'
BEGIN;
SELECT format(
    'CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOINHERIT PASSWORD %L',
    :'app_user',
    :'app_password'
)
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = :'app_user')
\gexec

SELECT format('REVOKE ALL ON DATABASE %I FROM PUBLIC', :'app_db')
\gexec

SELECT format('GRANT CONNECT ON DATABASE %I TO %I', :'app_db', :'app_user')
\gexec

REVOKE ALL ON SCHEMA public FROM PUBLIC;
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;

SELECT format('GRANT USAGE ON SCHEMA public TO %I', :'app_user')
\gexec

SELECT format('ALTER ROLE %I CONNECTION LIMIT %s', :'app_user', :'app_connection_limit')
\gexec

SELECT format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', :'app_user')
\gexec

SELECT format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO %I', :'app_user')
\gexec

-- Carve protected objects back out of the broad grant above. At bootstrap
-- they normally do not exist yet (migrations create them later, under the
-- owner role); the guards keep the script repeatable if it is ever re-run.
-- The role name travels into the DO block through a transaction-local
-- setting: psql does not interpolate variables inside dollar-quoted bodies.
SELECT set_config('pencil2.app_user', :'app_user', true);

DO $$
BEGIN
    IF to_regclass('public.audit_log') IS NOT NULL THEN
        EXECUTE format('REVOKE UPDATE, DELETE ON public.audit_log FROM %I', current_setting('pencil2.app_user'));
    END IF;

    IF to_regclass('public."__EFMigrationsHistory"') IS NOT NULL THEN
        EXECUTE format('REVOKE INSERT, UPDATE, DELETE ON public."__EFMigrationsHistory" FROM %I', current_setting('pencil2.app_user'));
        EXECUTE format('GRANT SELECT ON public."__EFMigrationsHistory" TO %I', current_setting('pencil2.app_user'));
    END IF;

    IF to_regclass('school_identity.identity') IS NOT NULL THEN
        EXECUTE format('GRANT USAGE ON SCHEMA school_identity TO %I', current_setting('pencil2.app_user'));
        EXECUTE format('REVOKE ALL ON school_identity.identity FROM %I', current_setting('pencil2.app_user'));
        EXECUTE format('GRANT SELECT ON school_identity.identity TO %I', current_setting('pencil2.app_user'));
    END IF;
END
$$;

-- Defaults cover only future public tables/sequences created by the owner;
-- school_identity and registry schemas are outside public by design.
SELECT format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I', :'owner_role', :'app_user')
\gexec

SELECT format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO %I', :'owner_role', :'app_user')
\gexec
COMMIT;
EOSQL
