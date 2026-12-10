#!/usr/bin/env bash
# Idempotently applies the role hardening that fresh clusters receive from
# initdb/01-create-app-role.sh. Safe to run against an existing Pencil2 database
# while Pencil2.Server is stopped or during a controlled maintenance window.

set -euo pipefail
umask 077

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
ENV_FILE="${PENCIL2_DEPLOY_ENV_FILE:-${DEPLOY_DIR}/.env}"
COMPOSE=(docker compose)

CALLER_COMPOSE_FILE="${COMPOSE_FILE:-}"
CALLER_COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-}"

if [[ -f "${ENV_FILE}" ]]; then
    COMPOSE+=(--env-file "${ENV_FILE}")
    set -a
    # shellcheck disable=SC1090
    source "${ENV_FILE}"
    set +a
fi

if [[ -n "${CALLER_COMPOSE_FILE}" ]]; then
    export COMPOSE_FILE="${CALLER_COMPOSE_FILE}"
elif [[ -z "${COMPOSE_FILE:-}" ]]; then
    export COMPOSE_FILE="${DEPLOY_DIR}/docker-compose.yml"
fi
if [[ -n "${CALLER_COMPOSE_PROJECT_NAME}" ]]; then
    export COMPOSE_PROJECT_NAME="${CALLER_COMPOSE_PROJECT_NAME}"
fi

cd "${DEPLOY_DIR}"

: "${POSTGRES_DB:?POSTGRES_DB must be set}"
: "${POSTGRES_USER:?POSTGRES_USER must be set}"
: "${POSTGRES_PASSWORD:?POSTGRES_PASSWORD must be set}"
: "${POSTGRES_APP_USER:?POSTGRES_APP_USER must be set}"
if [[ "${POSTGRES_APP_USER}" == "${POSTGRES_USER}" ]]; then
    echo "ERROR: POSTGRES_APP_USER must be different from POSTGRES_USER." >&2
    exit 1
fi
POSTGRES_APP_CONNECTION_LIMIT="${POSTGRES_APP_CONNECTION_LIMIT:-40}"

if [[ ! "${POSTGRES_APP_CONNECTION_LIMIT}" =~ ^[1-9][0-9]*$ ]]; then
    echo "ERROR: POSTGRES_APP_CONNECTION_LIMIT must be a positive integer." >&2
    exit 1
fi
if ! command -v docker >/dev/null 2>&1; then
    echo "ERROR: docker is required." >&2
    exit 1
fi

PGPASSWORD="${POSTGRES_PASSWORD}" "${COMPOSE[@]}" exec -e PGPASSWORD -T postgres \
    psql -v ON_ERROR_STOP=1 -U "${POSTGRES_USER}" -d "${POSTGRES_DB}" \
    -v app_user="${POSTGRES_APP_USER}" \
    -v app_connection_limit="${POSTGRES_APP_CONNECTION_LIMIT}" \
    -v app_db="${POSTGRES_DB}" \
    -v owner_role="${POSTGRES_USER}" <<'EOSQL'
BEGIN;
SELECT format('REVOKE ALL ON DATABASE %I FROM PUBLIC', :'app_db')
\gexec

SELECT format('GRANT CONNECT ON DATABASE %I TO %I', :'app_db', :'app_user')
\gexec

REVOKE ALL ON SCHEMA public FROM PUBLIC;

SELECT format('GRANT USAGE ON SCHEMA public TO %I', :'app_user')
\gexec

SELECT format('ALTER ROLE %I NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOINHERIT CONNECTION LIMIT %s', :'app_user', :'app_connection_limit')
\gexec

SELECT format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', :'app_user')
\gexec

SELECT format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO %I', :'app_user')
\gexec

SELECT format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I', :'owner_role', :'app_user')
\gexec

SELECT format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO %I', :'owner_role', :'app_user')
\gexec
COMMIT;
EOSQL

echo "[$(date -u +%FT%TZ)] PostgreSQL role hardening applied."
