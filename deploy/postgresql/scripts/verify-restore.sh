#!/usr/bin/env bash
# Automated restore-verification script for Pencil2 encrypted PostgreSQL backups.
# Decrypts the latest (or specified) .dump.age archive using AGE_IDENTITY_FILE,
# restores into a disposable temporary database inside the Postgres container,
# checks schema and core-table row floors, drops the temp DB, and reports PASS/FAIL.
#
# O10 integrity gate (multi-school batch 11): when INTEGRITY_BUNDLE_DIR is set
# (or REQUIRE_INTEGRITY_BUNDLE=1), the fixed-version evidence bundle for the
# tenant is verified first via `monitoring/monitor.py integrity` -- permanent
# files and WAL segments must exist with the recorded size/SHA-256, the WAL
# sequence and archive_status must be continuous, and the last recoverable
# point must be within INTEGRITY_RPO_MINUTES (default 15, proposed D03 lab
# target). Every verification or restore failure records a tenant-named alarm
# (<alarm-dir>/<tenant>.integrity.json plus integrity-alarms.jsonl), removes
# the tenant's integrity-success stamp so backup success cannot be declared
# again until a clean re-verification, and exits non-zero -- never a false
# PASS. Alarm records contain only tenant, reason code, an optional basename,
# and timestamps. This script restores only into a disposable database; the
# alarm/monitoring role is separate from any production restore execution.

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
CALLER_RESTORE_ROW_MINIMUMS="${RESTORE_ROW_MINIMUMS:-}"
CALLER_COMPOSE_FILE="${COMPOSE_FILE:-}"
CALLER_COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-}"
CALLER_POSTGRES_DB="${POSTGRES_DB:-}"
CALLER_POSTGRES_USER="${POSTGRES_USER:-}"
CALLER_POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-}"
CALLER_TENANT_ID="${TENANT_ID:-}"
CALLER_INTEGRITY_BUNDLE_DIR="${INTEGRITY_BUNDLE_DIR:-}"
CALLER_INTEGRITY_ALARM_DIR="${INTEGRITY_ALARM_DIR:-}"
CALLER_REQUIRE_INTEGRITY_BUNDLE="${REQUIRE_INTEGRITY_BUNDLE:-}"
CALLER_INTEGRITY_RPO_MINUTES="${INTEGRITY_RPO_MINUTES:-}"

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
if [[ -n "${CALLER_RESTORE_ROW_MINIMUMS}" ]]; then
    RESTORE_ROW_MINIMUMS="${CALLER_RESTORE_ROW_MINIMUMS}"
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
if [[ -n "${CALLER_TENANT_ID}" ]]; then
    TENANT_ID="${CALLER_TENANT_ID}"
fi
if [[ -n "${CALLER_INTEGRITY_BUNDLE_DIR}" ]]; then
    INTEGRITY_BUNDLE_DIR="${CALLER_INTEGRITY_BUNDLE_DIR}"
fi
if [[ -n "${CALLER_INTEGRITY_ALARM_DIR}" ]]; then
    INTEGRITY_ALARM_DIR="${CALLER_INTEGRITY_ALARM_DIR}"
fi
if [[ -n "${CALLER_REQUIRE_INTEGRITY_BUNDLE}" ]]; then
    REQUIRE_INTEGRITY_BUNDLE="${CALLER_REQUIRE_INTEGRITY_BUNDLE}"
fi
if [[ -n "${CALLER_INTEGRITY_RPO_MINUTES}" ]]; then
    INTEGRITY_RPO_MINUTES="${CALLER_INTEGRITY_RPO_MINUTES}"
fi

cd "${DEPLOY_DIR}"

: "${POSTGRES_DB:?POSTGRES_DB must be set}"
: "${POSTGRES_USER:?POSTGRES_USER must be set}"
: "${POSTGRES_PASSWORD:?POSTGRES_PASSWORD must be set}"
: "${AGE_IDENTITY_FILE:?AGE_IDENTITY_FILE must point to the age private key file}"

BACKUP_DIR="${BACKUP_DIR:-/var/backups/pencil2}"

# --- O10 integrity alarm state (tenant-named, blocks false success) ---
INTEGRITY_TENANT_RAW="${TENANT_ID:-${POSTGRES_DB}}"
INTEGRITY_TENANT="$(printf '%s' "${INTEGRITY_TENANT_RAW}" | tr -cd 'A-Za-z0-9_.-' | cut -c1-128)"
if [[ -z "${INTEGRITY_TENANT}" ]]; then
    INTEGRITY_TENANT="unknown"
fi
INTEGRITY_ALARM_DIR="${INTEGRITY_ALARM_DIR:-${PENCIL2_MONITORING_DIR:-${BACKUP_DIR}/integrity-alarms}}"
INTEGRITY_RPO_MINUTES="${INTEGRITY_RPO_MINUTES:-15}"
if [[ ! "${INTEGRITY_RPO_MINUTES}" =~ ^[0-9]+$ ]] || (( 10#${INTEGRITY_RPO_MINUTES} < 1 || 10#${INTEGRITY_RPO_MINUTES} > 1440 )); then
    echo "ERROR: INTEGRITY_RPO_MINUTES must be an integer between 1 and 1440." >&2
    exit 1
fi

write_integrity_record() {
    local status="$1" reason="$2" detail="${3:-}"
    local stamp tmp record extra=""
    stamp="$(date -u +%FT%TZ)"
    mkdir -p "${INTEGRITY_ALARM_DIR}" || return 1
    if [[ -n "${detail}" ]]; then
        extra="\"detail\":\"$(printf '%s' "${detail}" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g')\","
    fi
    record="{\"schema\":1,\"status\":\"${status}\",\"incident\":\"backup-integrity-${INTEGRITY_TENANT}\",\"tenantId\":\"${INTEGRITY_TENANT}\",\"stage\":\"integrity\",${extra}\"reason\":\"${reason}\",\"measuredAtUtc\":\"${stamp}\",\"checkedAtUtc\":\"${stamp}\"}"
    tmp="$(mktemp "${INTEGRITY_ALARM_DIR}/.integrity.XXXXXXXX")" || return 1
    if ! printf '%s\n' "${record}" > "${tmp}"; then
        rm -f -- "${tmp}"
        return 1
    fi
    if ! mv -fT "${tmp}" "${INTEGRITY_ALARM_DIR}/${INTEGRITY_TENANT}.integrity.json"; then
        rm -f -- "${tmp}"
        return 1
    fi
    if [[ "${status}" == "ok" ]]; then
        printf '%s\n' "${record}" > "${INTEGRITY_ALARM_DIR}/${INTEGRITY_TENANT}.integrity-success.json" || return 1
    else
        rm -f -- "${INTEGRITY_ALARM_DIR}/${INTEGRITY_TENANT}.integrity-success.json"
        printf '%s\n' "${record}" >> "${INTEGRITY_ALARM_DIR}/integrity-alarms.jsonl" || return 1
    fi
}

emit_integrity_alarm() {
    write_integrity_record failed "$1" "${2:-}" ||
        echo "ERROR: cannot record the integrity alarm for tenant ${INTEGRITY_TENANT}." >&2
}

fail_integrity() {
    local reason="$1" message="$2"
    emit_integrity_alarm "${reason}" "${3:-}"
    echo "FAIL: ${message} (tenant=${INTEGRITY_TENANT}, reason=${reason})" >&2
    exit 1
}

clear_integrity_block() {
    if ! write_integrity_record ok ok ""; then
        echo "ERROR: cannot record the successful integrity re-verification for tenant ${INTEGRITY_TENANT}." >&2
        exit 1
    fi
}

RESTORE_ROW_MINIMUMS="${RESTORE_ROW_MINIMUMS:-}"
MIN_TABLES="$(printf '%s' "${MIN_TABLES:-0}" | tr -d '[:space:]')"
if [[ ! "${MIN_TABLES}" =~ ^(0|[1-9][0-9]*)$ ]]; then
    echo "ERROR: MIN_TABLES must be a non-negative integer." >&2
    exit 1
fi
if [[ -z "${RESTORE_ROW_MINIMUMS}" ]]; then
    fail_integrity "evidence-invalid" "RESTORE_ROW_MINIMUMS is empty; set explicit row floors for core tables before verification."
fi
if [[ -z "${CALLER_AGE_IDENTITY_FILE}" && "${STAGING_SYNTHETIC_ONLY:-}" != "1" ]]; then
    echo "FAIL: Production restore verification requires AGE_IDENTITY_FILE to be supplied transiently by the caller, not stored in .env." >&2
    exit 1
fi

for cmd in docker age sha256sum; do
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
    fail_integrity "evidence-missing" "No encrypted backup archive found in '${BACKUP_DIR}'."
fi

MANIFEST_FILE="${TARGET_ARCHIVE}.sha256"
if [[ ! -f "${MANIFEST_FILE}" ]]; then
    fail_integrity "evidence-missing" "Backup manifest not found (${MANIFEST_FILE})."
fi
mapfile -t MANIFEST_LINES < "${MANIFEST_FILE}"
if [[ "${#MANIFEST_LINES[@]}" -ne 1 || ! "${MANIFEST_LINES[0]}" =~ ^([[:xdigit:]]{64})[[:space:]]{2}([^[:space:]]+)$ ]]; then
    fail_integrity "evidence-invalid" "Invalid checksum manifest: ${MANIFEST_FILE}"
fi
if [[ "${BASH_REMATCH[2]}" != "$(basename "${TARGET_ARCHIVE}")" ]]; then
    fail_integrity "evidence-invalid" "Checksum manifest names an unexpected archive: ${BASH_REMATCH[2]}"
fi
ACTUAL_SHA256="$(sha256sum "${TARGET_ARCHIVE}" | awk '{print $1}')"
if [[ "${BASH_REMATCH[1]}" != "${ACTUAL_SHA256}" ]]; then
    fail_integrity "permanent-file-fingerprint-mismatch" "SHA-256 mismatch for $(basename "${TARGET_ARCHIVE}")."
fi

# O10: verify the fixed-version permanent-file/WAL bundle before any restore.
# The checker records its own tenant-named alarm on rejection; this script
# then exits non-zero without overwriting that reason or declaring success.
if [[ -n "${INTEGRITY_BUNDLE_DIR:-}" || "${REQUIRE_INTEGRITY_BUNDLE:-}" == "1" ]]; then
    if [[ -z "${INTEGRITY_BUNDLE_DIR:-}" ]]; then
        fail_integrity "evidence-missing" "Integrity bundle verification is required but INTEGRITY_BUNDLE_DIR is not set."
    fi
    MONITOR_PY="${DEPLOY_DIR}/monitoring/monitor.py"
    if [[ ! -f "${MONITOR_PY}" ]]; then
        fail_integrity "evidence-invalid" "Integrity checker not found next to this script; refusing to declare success."
    fi
    PYTHON_BIN="$(command -v python3 || command -v python || true)"
    if [[ -z "${PYTHON_BIN}" ]]; then
        fail_integrity "evidence-invalid" "python3/python is required for integrity-bundle verification; refusing to declare success."
    fi
    if ! "${PYTHON_BIN}" "${MONITOR_PY}" integrity \
        --bundle "${INTEGRITY_BUNDLE_DIR}" \
        --state-dir "${INTEGRITY_ALARM_DIR}" \
        --tenant-id "${INTEGRITY_TENANT_RAW}" \
        --rpo-minutes "${INTEGRITY_RPO_MINUTES}"; then
        echo "FAIL: Integrity bundle verification failed for tenant ${INTEGRITY_TENANT}; see the recorded alarm." >&2
        exit 1
    fi
fi

TEMP_DB="pencil2_verify_$(date -u +%Y%m%d%H%M%S)_$$"
export PGPASSWORD="${POSTGRES_PASSWORD}"
PG_EXEC=("${COMPOSE[@]}" exec -e PGPASSWORD -T postgres)

drop_verification_database() {
    if ! "${PG_EXEC[@]}" \
        psql -U "${POSTGRES_USER}" -d postgres -v ON_ERROR_STOP=1 \
        -c "DROP DATABASE IF EXISTS \"${TEMP_DB}\" WITH (FORCE);" >/dev/null; then
        echo "ERROR: Could not remove disposable database ${TEMP_DB}." >&2
        exit 1
    fi
}

echo "[$(date -u +%FT%TZ)] Creating disposable verification database '${TEMP_DB}'..."
"${PG_EXEC[@]}" \
    psql -U "${POSTGRES_USER}" -d postgres -v ON_ERROR_STOP=1 \
    -c "CREATE DATABASE \"${TEMP_DB}\" WITH ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C' TEMPLATE template0;" >/dev/null
trap drop_verification_database EXIT

echo "[$(date -u +%FT%TZ)] Decrypting and restoring '$(basename "${TARGET_ARCHIVE}")'..."
if ! age -d -i "${AGE_IDENTITY_FILE}" "${TARGET_ARCHIVE}" \
    | "${PG_EXEC[@]}" \
        pg_restore -U "${POSTGRES_USER}" -d "${TEMP_DB}" --format=custom --no-owner --no-privileges --exit-on-error; then
    fail_integrity "restore-failed" "Decrypt/restore into the disposable verification database failed."
fi

SELECT_ONE="$(
    "${PG_EXEC[@]}" \
        psql -U "${POSTGRES_USER}" -d "${TEMP_DB}" -tAc "SELECT 1;" | tr -d '[:space:]'
)"
if [[ "${SELECT_ONE}" != "1" ]]; then
    fail_integrity "restore-verification-failed" "SELECT 1 returned '${SELECT_ONE}' in the disposable verification database."
fi

TABLE_COUNT="$(
    "${PG_EXEC[@]}" \
        psql -U "${POSTGRES_USER}" -d "${TEMP_DB}" -tAc \
        "SELECT count(*) FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema');" | tr -d '[:space:]'
)"

echo "[$(date -u +%FT%TZ)] Verified SELECT 1 = ${SELECT_ONE}; user table count = ${TABLE_COUNT} (minimum required: ${MIN_TABLES})."

if (( TABLE_COUNT < MIN_TABLES )); then
    fail_integrity "restore-verification-failed" "Restored table count (${TABLE_COUNT}) is below MIN_TABLES (${MIN_TABLES})."
fi

IFS=',' read -r -a ROW_CHECKS <<< "${RESTORE_ROW_MINIMUMS}"
for row_check in "${ROW_CHECKS[@]}"; do
    if [[ ! "${row_check}" =~ ^([a-z_][a-z0-9_]*):([0-9]|[1-9][0-9]*)$ ]]; then
        fail_integrity "evidence-invalid" "Invalid RESTORE_ROW_MINIMUMS entry '${row_check}' (expected table:minimum)."
    fi
    table="${BASH_REMATCH[1]}"
    minimum="${BASH_REMATCH[2]}"
    row_count="$(
        "${PG_EXEC[@]}" \
            psql -U "${POSTGRES_USER}" -d "${TEMP_DB}" -v ON_ERROR_STOP=1 -tAc \
            "SELECT count(*) FROM public.\"${table}\";"
    )"
    row_count="$(printf '%s' "${row_count}" | tr -d '[:space:]')"
    if [[ ! "${row_count}" =~ ^[0-9]+$ ]] || (( row_count < minimum )); then
        fail_integrity "restore-verification-failed" "Restored public.${table} row count ${row_count:-invalid} is below required minimum ${minimum}."
    fi
    echo "[$(date -u +%FT%TZ)] Restored public.${table}: rows=${row_count}, minimum=${minimum}."
done

trap - EXIT
drop_verification_database
# Only a fully clean re-verification clears a prior integrity block.
clear_integrity_block
echo "PASS: Restore verification succeeded for $(basename "${TARGET_ARCHIVE}") (tables=${TABLE_COUNT})."
