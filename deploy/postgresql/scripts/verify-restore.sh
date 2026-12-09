#!/usr/bin/env bash
# Automated restore-verification script for Pencil2 encrypted PostgreSQL backups.
# Decrypts the latest (or specified) .dump.age archive using AGE_IDENTITY_FILE,
# restores into a disposable temporary database inside the Postgres container,
# checks SELECT 1 and table count, drops the temp DB, and reports PASS/FAIL.

set -euo pipefail
umask 077

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
ENV_FILE="${PENCIL2_DEPLOY_ENV_FILE:-${DEPLOY_DIR}/.env}"
COMPOSE=(docker compose)

# Preserve caller-supplied overrides before sourcing .env so inline invocation like
# `AGE_IDENTITY_FILE=/path/to/escrow/age.key ./scripts/verify-restore.sh` is not overwritten.
CALLER_AGE_IDENTITY_FILE="${AGE_IDENTITY_FILE:-}"
CALLER_BACKUP_DIR="${BACKUP_DIR:-}"
CALLER_MIN_TABLES="${MIN_TABLES:-}"
CALLER_COMPOSE_FILE="${COMPOSE_FILE:-}"
CALLER_COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-}"
CALLER_POSTGRES_DB="${POSTGRES_DB:-}"
CALLER_POSTGRES_USER="${POSTGRES_USER:-}"
CALLER_POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-}"

if [[ -f "${ENV_FILE}" ]]; then
    COMPOSE+=(--env-file "${ENV_FILE}")
    set -a
    # shellcheck disable=SC1090
    source "${ENV_FILE}"
    set +a
fi

if [[ -n "${CALLER_AGE_IDENTITY_FILE}" ]]; then
    AGE_IDENTITY_FILE="${CALLER_AGE_IDENTITY_FILE}"
fi
if [[ -n "${CALLER_BACKUP_DIR}" ]]; then
    BACKUP_DIR="${CALLER_BACKUP_DIR}"
fi
if [[ -n "${CALLER_MIN_TABLES}" ]]; then
    MIN_TABLES="${CALLER_MIN_TABLES}"
fi
if [[ -n "${CALLER_COMPOSE_FILE}" ]]; then
    export COMPOSE_FILE="${CALLER_COMPOSE_FILE}"
elif [[ -z "${COMPOSE_FILE:-}" ]]; then
    export COMPOSE_FILE="${DEPLOY_DIR}/docker-compose.yml"
fi
if [[ -n "${CALLER_COMPOSE_PROJECT_NAME}" ]]; then
    export COMPOSE_PROJECT_NAME="${CALLER_COMPOSE_PROJECT_NAME}"
fi
if [[ -n "${CALLER_POSTGRES_DB}" ]]; then
    POSTGRES_DB="${CALLER_POSTGRES_DB}"
fi
if [[ -n "${CALLER_POSTGRES_USER}" ]]; then
    POSTGRES_USER="${CALLER_POSTGRES_USER}"
fi
if [[ -n "${CALLER_POSTGRES_PASSWORD}" ]]; then
    POSTGRES_PASSWORD="${CALLER_POSTGRES_PASSWORD}"
fi

cd "${DEPLOY_DIR}"

: "${POSTGRES_DB:?POSTGRES_DB must be set}"
: "${POSTGRES_USER:?POSTGRES_USER must be set}"
: "${AGE_IDENTITY_FILE:?AGE_IDENTITY_FILE must point to the age private key file}"

BACKUP_DIR="${BACKUP_DIR:-/var/backups/pencil2}"
MIN_TABLES="$(printf '%s' "${MIN_TABLES:-0}" | tr -d '[:space:]')"
if [[ ! "${MIN_TABLES}" =~ ^(0|[1-9][0-9]*)$ ]]; then
    echo "ERROR: MIN_TABLES must be a non-negative integer." >&2
    exit 1
fi

for cmd in docker age sha256sum mktemp; do
    if ! command -v "${cmd}" >/dev/null 2>&1; then
        echo "ERROR: required command not found: ${cmd}" >&2
        exit 1
    fi
done

if [[ ! -r "${AGE_IDENTITY_FILE}" ]]; then
    echo "ERROR: AGE_IDENTITY_FILE is missing or unreadable: ${AGE_IDENTITY_FILE}" >&2
    exit 1
fi

TARGET_ARCHIVE="${1:-}"
if [[ -z "${TARGET_ARCHIVE}" ]]; then
    TARGET_ARCHIVE="$(find "${BACKUP_DIR}" -maxdepth 1 -type f -name "pencil2_${POSTGRES_DB}_*.dump.age" | sort | tail -n 1)"
fi

if [[ -z "${TARGET_ARCHIVE}" || ! -f "${TARGET_ARCHIVE}" ]]; then
    echo "FAIL: No encrypted backup archive found in '${BACKUP_DIR}'." >&2
    exit 1
fi

MANIFEST_FILE="${TARGET_ARCHIVE}.sha256"
if [[ -f "${MANIFEST_FILE}" ]]; then
    (
        cd "$(dirname "${TARGET_ARCHIVE}")"
        sha256sum -c "$(basename "${MANIFEST_FILE}")"
    )
elif [[ "${STAGING_SYNTHETIC_ONLY:-}" == 1 ]]; then
    echo "FAIL: Staging backup manifest not found (${MANIFEST_FILE})." >&2
    exit 1
else
    echo "WARN: Manifest not found (${MANIFEST_FILE}); skipping SHA-256 check."
fi

TEMP_DB="pencil2_verify_$(date -u +%Y%m%d%H%M%S)_$$"
WORK_DIR="$(mktemp -d)"

cleanup() {
    rm -rf "${WORK_DIR}"
    "${COMPOSE[@]}" exec -T postgres \
        psql -U "${POSTGRES_USER}" -d postgres -v ON_ERROR_STOP=1 \
        -c "DROP DATABASE IF EXISTS \"${TEMP_DB}\" WITH (FORCE);" >/dev/null 2>&1 || true
}
trap cleanup EXIT

echo "[$(date -u +%FT%TZ)] Creating disposable verification database '${TEMP_DB}'..."
"${COMPOSE[@]}" exec -T postgres \
    psql -U "${POSTGRES_USER}" -d postgres -v ON_ERROR_STOP=1 \
    -c "CREATE DATABASE \"${TEMP_DB}\" WITH ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C' TEMPLATE template0;" >/dev/null

echo "[$(date -u +%FT%TZ)] Decrypting and restoring '$(basename "${TARGET_ARCHIVE}")'..."
age -d -i "${AGE_IDENTITY_FILE}" "${TARGET_ARCHIVE}" \
    | "${COMPOSE[@]}" exec -T postgres \
        pg_restore -U "${POSTGRES_USER}" -d "${TEMP_DB}" --format=custom --no-owner --no-privileges --exit-on-error

SELECT_ONE="$(
    "${COMPOSE[@]}" exec -T postgres \
        psql -U "${POSTGRES_USER}" -d "${TEMP_DB}" -tAc "SELECT 1;" | tr -d '[:space:]'
)"
if [[ "${SELECT_ONE}" != "1" ]]; then
    echo "FAIL: SELECT 1 returned '${SELECT_ONE}' in '${TEMP_DB}'." >&2
    exit 1
fi

TABLE_COUNT="$(
    "${COMPOSE[@]}" exec -T postgres \
        psql -U "${POSTGRES_USER}" -d "${TEMP_DB}" -tAc \
        "SELECT count(*) FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema');" | tr -d '[:space:]'
)"

echo "[$(date -u +%FT%TZ)] Verified SELECT 1 = ${SELECT_ONE}; user table count = ${TABLE_COUNT} (minimum required: ${MIN_TABLES})."

if (( TABLE_COUNT < MIN_TABLES )); then
    echo "FAIL: Restored table count (${TABLE_COUNT}) is below MIN_TABLES (${MIN_TABLES})." >&2
    exit 1
fi

echo "PASS: Restore verification succeeded for $(basename "${TARGET_ARCHIVE}") (tables=${TABLE_COUNT})."
