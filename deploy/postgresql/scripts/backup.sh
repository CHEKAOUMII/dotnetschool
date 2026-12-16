#!/usr/bin/env bash
# Encrypted PostgreSQL backup for Pencil2 (multi-school, O04).
#
# Targets, in order:
#   1. the central registry database (kind "registry"), then
#   2. every school database listed in registry.tenants (kind "school"),
#      whatever its registry status (Active, Suspended, Maintenance, ...),
#      then - only when no registry is configured - the legacy single
#      POSTGRES_DB (kind "database").
# Discovery sources, first match wins:
#   - PENCIL2_REGISTRY_DATABASE: read tenant_id/database_name/status from
#     registry.tenants in that database. Discovery failure aborts the job
#     (coverage cannot be claimed); a single target failure never stops the
#     remaining targets and never lets the job report success.
#   - PENCIL2_BACKUP_DATABASES: comma-separated database names for an
#     isolated lab; the entry equal to PENCIL2_REGISTRY_DATABASE (if set)
#     is kind "registry", the rest kind "school" without tenant mapping.
#   - otherwise POSTGRES_DB alone (pre-multi-school behaviour).
#   - PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE (optional, absolute path):
#     Requires a detached SHA-256 signature in <path>.sig and an independently
#     provisioned PEM public key at PENCIL2_LEDGER_PUBLIC_KEY_FILE. Only a
#     signed snapshot can exclude an Archived tenant from discovery.
#     the independent append-only revocation/purge ledger (JSON lines,
#     contiguous seq from 1). When set, registry discovery also reads
#     access_generation and skips a school target only when the ledger
#     proves that exact tenant generation OperationallyDeleted or
#     BackupExpiryVerified (exclude-proven-purged-generation); a new
#     generation is never skipped because an older one was purged, and
#     a missing live database still fails its dump explicitly. When
#     unset, discovery is exactly the behaviour above. A set-but-missing,
#     unreadable or gapped ledger aborts discovery (no coverage claimed).
# The backup role therefore needs SELECT on registry.tenants (or
# registry.routing) plus pg_dump rights on every target database.
#
# Per target, streamed pg_dump -Fc | age into a mktemp work directory
# (umask 077; no unencrypted dump ever touches disk), then published
# atomically next to the other archives as:
#   pencil2_<db>_<UTC>.dump.age            (age-encrypted custom dump)
#   pencil2_<db>_<UTC>.dump.age.sha256     (one-line "<sha256>  <name>",
#                                           unchanged format for
#                                           verify-restore.sh)
#   pencil2_<db>_<UTC>.dump.age.meta.json  (pencil2.backup-target.v1:
#                                           database, kind, tenantId,
#                                           status, schemaVersion,
#                                           snapshotAtUtc, sha256,
#                                           sizeBytes, filesManifest,
#                                           filesManifestSha256)
#   pencil2_<db>_<UTC>.dump.age.files.json (pencil2.files.v1 permanent
#                                           files of this tenant: id =
#                                           path relative to
#                                           <storage>/<tenantId-N>,
#                                           size, sha256; transient
#                                           staged-uploads/,
#                                           import-previews/ and
#                                           temp-outputs/ are excluded
#                                           and invalidated on restore)
# schemaVersion is the newest EF MigrationId for a school database and
# "registry-tables-md5:<md5>" over registry table names for the registry.
# PENCIL2_SCHOOL_STORAGE_ROOT (absolute host path) enables the files
# manifest; without a tenant mapping the manifest is legitimately empty.
#
# Off-host copies stay inside Morocco only: OCI af-casablanca-1 or a
# school LAN mirror. MOROCCO_SYNC_MODE=none is synthetic staging only.
# Retention (BACKUP_RETENTION_DAYS, default 14) prunes each target's old
# archives only after that target's off-host copy verified (or, in
# synthetic "none" mode, after its local copy succeeded).
#
# This is the daily logical dump. The proposed D03 loss target of
# 15 minutes additionally requires continuous WAL archiving (spec 3.5);
# this script alone does not provide it.

set -euo pipefail
umask 077

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
ENV_FILE="${PENCIL2_DEPLOY_ENV_FILE:-${DEPLOY_DIR}/.env}"
COMPOSE=(docker compose)

# Caller exports win over .env so a staging drill can select the staging compose
# project, a local backup directory, and a disposable age recipient.
CALLER_BACKUP_DIR="${BACKUP_DIR:-}"
CALLER_AGE_RECIPIENT="${AGE_RECIPIENT:-}"
CALLER_MOROCCO_SYNC_MODE="${MOROCCO_SYNC_MODE:-}"
CALLER_COMPOSE_FILE="${COMPOSE_FILE:-}"
CALLER_COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-}"
CALLER_POSTGRES_DB="${POSTGRES_DB:-}"
CALLER_POSTGRES_USER="${POSTGRES_USER:-}"
CALLER_POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-}"
CALLER_PENCIL2_BACKUP_DATABASES="${PENCIL2_BACKUP_DATABASES:-}"
CALLER_PENCIL2_REGISTRY_DATABASE="${PENCIL2_REGISTRY_DATABASE:-}"
CALLER_PENCIL2_SCHOOL_STORAGE_ROOT="${PENCIL2_SCHOOL_STORAGE_ROOT:-}"
CALLER_PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE="${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE:-}"
CALLER_PENCIL2_LEDGER_PUBLIC_KEY_FILE="${PENCIL2_LEDGER_PUBLIC_KEY_FILE:-}"

if [[ -f "${ENV_FILE}" ]]; then
    COMPOSE+=(--env-file "${ENV_FILE}")
    set -a
    # shellcheck disable=SC1090
    source "${ENV_FILE}"
    set +a
fi

if [[ -n "${CALLER_BACKUP_DIR}" ]]; then
    BACKUP_DIR="${CALLER_BACKUP_DIR}"
fi
if [[ -n "${CALLER_AGE_RECIPIENT}" ]]; then
    AGE_RECIPIENT="${CALLER_AGE_RECIPIENT}"
fi
if [[ -n "${CALLER_MOROCCO_SYNC_MODE}" ]]; then
    MOROCCO_SYNC_MODE="${CALLER_MOROCCO_SYNC_MODE}"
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
if [[ -n "${CALLER_PENCIL2_BACKUP_DATABASES}" ]]; then
    PENCIL2_BACKUP_DATABASES="${CALLER_PENCIL2_BACKUP_DATABASES}"
fi
if [[ -n "${CALLER_PENCIL2_REGISTRY_DATABASE}" ]]; then
    PENCIL2_REGISTRY_DATABASE="${CALLER_PENCIL2_REGISTRY_DATABASE}"
fi
if [[ -n "${CALLER_PENCIL2_SCHOOL_STORAGE_ROOT}" ]]; then
    PENCIL2_SCHOOL_STORAGE_ROOT="${CALLER_PENCIL2_SCHOOL_STORAGE_ROOT}"
fi
if [[ -n "${CALLER_PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" ]]; then
    PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE="${CALLER_PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}"
fi
if [[ -n "${CALLER_PENCIL2_LEDGER_PUBLIC_KEY_FILE}" ]]; then
    PENCIL2_LEDGER_PUBLIC_KEY_FILE="${CALLER_PENCIL2_LEDGER_PUBLIC_KEY_FILE}"
fi

cd "${DEPLOY_DIR}"

# Only aggregate status leaves the backup directory. The operator provisions a
# separate private directory, never the archive volume, for read-only consumers.
evidence_dir="${PENCIL2_MONITORING_DIR:-}"
started_at="$(date -u +%FT%TZ)"
stage=local
LOCAL_PUBLISHED=0
EXTERNAL_PUBLISHED=0
publish_evidence() {
    [[ -n "${evidence_dir}" ]] || return 0
    local name="$1" status="$2" extra="" temp
    if [[ "$name" == job ]]; then
        extra=",\"startedAtUtc\":\"$started_at\""
    fi
    temp="$(mktemp "${evidence_dir}/.status.XXXXXXXX")" || return 1
    if printf '{"status":"%s","measuredAtUtc":"%s"%s}\n' "$status" "${3:-$(date -u +%FT%TZ)}" "$extra" > "$temp" &&
        chmod 640 "$temp" && mv -fT "$temp" "${evidence_dir}/$name.json"; then
        return 0
    fi
    rm -f -- "$temp"
    return 1
}

record_evidence() {
    publish_evidence "$@" || echo "WARNING: cannot publish $1 monitoring evidence." >&2
}

# Describe this verified copy's policy only (encryption/checksum kind and the
# retention setting in effect); never the key, recipient, or archive location.
publish_backup_policy() {
    [[ -n "$evidence_dir" ]] || return 0
    local temp
    temp="$(mktemp "${evidence_dir}/.backup-policy.XXXXXXXX")" || return 1
    if printf '{"schema":1,"measuredAtUtc":"%s","retentionDays":%s,"encryption":"age","checksum":"sha256"}\n' \
        "$verified_at" "$BACKUP_RETENTION_DAYS" > "$temp" &&
        chmod 640 "$temp" && mv -fT "$temp" "${evidence_dir}/backup-policy.json"; then
        return 0
    fi
    rm -f -- "$temp"
    return 1
}

# Published only after every target's off-host copy verified. Size is the
# sum of the encrypted archives of this run.
publish_recovery_metrics() {
    [[ -n "$evidence_dir" ]] || return 0
    local temp elapsed
    elapsed=$((SECONDS - backup_start_seconds))
    temp="$(mktemp "${evidence_dir}/.recovery.XXXXXXXX")" || return 1
    if printf '{"schema":"pencil2.recovery.v2","measuredAtUtc":"%s","backupSizeBytes":%s,"backupDurationSeconds":%s,"backupStartedAtUtc":"%s"}\n' \
        "$verified_at" "$TOTAL_VERIFIED_BYTES" "$elapsed" "$started_at" > "$temp" &&
        chmod 640 "$temp" && mv -fT "$temp" "${evidence_dir}/recovery-v2.json"; then
        return 0
    fi
    rm -f -- "$temp"
    return 1
}

# Per-target outcomes for the operator. Identifiers only: kind, tenant id,
# status and error code - never database credentials, recipients or paths
# that could carry a secret.
publish_backup_targets() {
    [[ -n "$evidence_dir" ]] || return 0
    local temp joined fragment
    joined=""
    for fragment in "${TARGET_EVIDENCE_JSON[@]}"; do
        if [[ -n "$joined" ]]; then
            joined+=","
        fi
        joined+="$fragment"
    done
    temp="$(mktemp "${evidence_dir}/.backup-targets.XXXXXXXX")" || return 1
    if printf '{"schema":"pencil2.backup-targets.v1","measuredAtUtc":"%s","targets":[%s]}\n' \
        "$(date -u +%FT%TZ)" "$joined" > "$temp" &&
        chmod 640 "$temp" && mv -fT "$temp" "${evidence_dir}/backup-targets.json"; then
        return 0
    fi
    rm -f -- "$temp"
    return 1
}

finish_backup() {
    local result=$?
    if (( result != 0 )); then
        if (( LOCAL_PUBLISHED == 0 )) && [[ "$stage" == local ]]; then
            record_evidence local failed
        fi
        if (( EXTERNAL_PUBLISHED == 0 )) && [[ "$stage" == external ]]; then
            record_evidence external failed
        fi
        record_evidence job failed
    else
        record_evidence job ok
    fi
    if [[ -n "$WORK_DIR" ]]; then
        rm -rf -- "$WORK_DIR"
    fi
    return "$result"
}
WORK_DIR=""
trap finish_backup EXIT

: "${POSTGRES_DB:?POSTGRES_DB must be set}"
: "${POSTGRES_USER:?POSTGRES_USER must be set}"
: "${POSTGRES_PASSWORD:?POSTGRES_PASSWORD must be set}"
: "${AGE_RECIPIENT:?AGE_RECIPIENT (age1... public key) must be set}"

BACKUP_DIR="${BACKUP_DIR:-/var/backups/pencil2}"
BACKUP_RETENTION_DAYS="${BACKUP_RETENTION_DAYS:-14}"
MOROCCO_SYNC_MODE="${MOROCCO_SYNC_MODE:-}"
PENCIL2_BACKUP_DATABASES="${PENCIL2_BACKUP_DATABASES:-}"
PENCIL2_REGISTRY_DATABASE="${PENCIL2_REGISTRY_DATABASE:-}"
PENCIL2_SCHOOL_STORAGE_ROOT="${PENCIL2_SCHOOL_STORAGE_ROOT:-}"
PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE="${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE:-}"

if [[ -z "${MOROCCO_SYNC_MODE}" ]]; then
    echo "ERROR: MOROCCO_SYNC_MODE must be set (oci or lan_mirror for production)." >&2
    exit 1
fi
if [[ "${MOROCCO_SYNC_MODE}" == "none" && "${STAGING_SYNTHETIC_ONLY:-}" != "1" ]]; then
    echo "ERROR: MOROCCO_SYNC_MODE=none is allowed only for synthetic staging; production must use an off-host target." >&2
    exit 1
fi
if [[ "${MOROCCO_SYNC_MODE}" != "none" && "${MOROCCO_SYNC_MODE}" != "oci" && "${MOROCCO_SYNC_MODE}" != "lan_mirror" ]]; then
    echo "ERROR: Unsupported MOROCCO_SYNC_MODE='${MOROCCO_SYNC_MODE}' (expected: oci, lan_mirror, or none for synthetic staging)." >&2
    exit 1
fi
if [[ ! "${BACKUP_RETENTION_DAYS}" =~ ^[1-9][0-9]*$ ]]; then
    echo "ERROR: BACKUP_RETENTION_DAYS must be a positive integer." >&2
    exit 1
fi
if [[ -n "${PENCIL2_REGISTRY_DATABASE}" && ! "${PENCIL2_REGISTRY_DATABASE}" =~ ^[A-Za-z0-9_.-]+$ ]]; then
    echo "ERROR: PENCIL2_REGISTRY_DATABASE must be a plain database name." >&2
    exit 1
fi
if [[ -n "${PENCIL2_SCHOOL_STORAGE_ROOT}" && "${PENCIL2_SCHOOL_STORAGE_ROOT}" != /* ]]; then
    echo "ERROR: PENCIL2_SCHOOL_STORAGE_ROOT must be an absolute path." >&2
    exit 1
fi
if [[ -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" && "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" != /* ]]; then
    echo "ERROR: PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE must be an absolute path." >&2
    exit 1
fi
if [[ -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" && ! -r "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" ]]; then
    echo "ERROR: PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE is set but missing or unreadable; refusing discovery." >&2
    exit 1
fi
if [[ -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" && ! -r "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}.sig" ]]; then
    echo "ERROR: PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE.sig is missing or unreadable; refusing discovery." >&2
    exit 1
fi

for cmd in docker age sha256sum find mktemp cmp flock stat sort awk; do
    if ! command -v "${cmd}" >/dev/null 2>&1; then
        echo "ERROR: required command not found: ${cmd}" >&2
        exit 1
    fi
done
if [[ -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" ]] && ! command -v openssl >/dev/null 2>&1; then
    echo "ERROR: required command not found for signed external ledger: openssl" >&2
    exit 1
fi

case "${MOROCCO_SYNC_MODE}" in
    oci)
        : "${OCI_CASABLANCA_NAMESPACE:?OCI_CASABLANCA_NAMESPACE must be set for oci sync}"
        : "${OCI_CASABLANCA_BUCKET:?OCI_CASABLANCA_BUCKET must be set for oci sync}"
        if ! command -v oci >/dev/null 2>&1; then
            echo "ERROR: 'oci' CLI is required for MOROCCO_SYNC_MODE=oci" >&2
            exit 1
        fi
        ;;
    lan_mirror)
        : "${SCHOOL_MIRROR_TARGET:?SCHOOL_MIRROR_TARGET must be set for lan_mirror sync}"
        if [[ ! "${SCHOOL_MIRROR_TARGET}" =~ ^[[:alnum:]_][[:alnum:]_.-]*@([[:alnum:]][[:alnum:].-]*|\[[[:xdigit:]:]+\]):/[^[:cntrl:]]+$ ]]; then
            echo "ERROR: SCHOOL_MIRROR_TARGET must be an SSH destination in user@host:/path form." >&2
            exit 1
        fi
        if ! command -v rsync >/dev/null 2>&1; then
            echo "ERROR: 'rsync' is required for MOROCCO_SYNC_MODE=lan_mirror" >&2
            exit 1
        fi
        ;;
esac

mkdir -p "${BACKUP_DIR}"
chmod 700 "${BACKUP_DIR}"
exec 9<"${BACKUP_DIR}"
if ! flock -n 9; then
    # A second invocation must not overwrite the active job's evidence.
    trap - EXIT
    echo "ERROR: Another Pencil2 backup is already in progress." >&2
    exit 1
fi

record_evidence job running
backup_start_seconds=$SECONDS
WORK_DIR="$(mktemp -d "${BACKUP_DIR}/.backup.XXXXXXXX")"

# ---------------------------------------------------------------------------
# Target discovery and per-target results
# ---------------------------------------------------------------------------

TARGET_KINDS=()
TARGET_DATABASES=()
TARGET_TENANTS=()
TARGET_STATUSES=()
RESULT_OK=()
RESULT_ERROR=()
RESULT_SCHEMA=()
RESULT_SNAPSHOT=()
RESULT_SHA=()
RESULT_SIZE=()
RESULT_ARCHIVE=()
TARGET_EVIDENCE_JSON=()

json_escape() {
    local value="$1"
    value="${value//\\/\\\\}"
    value="${value//\"/\\\"}"
    printf '%s' "$value"
}

add_target() {
    local kind="$1" database="$2" tenant="$3" status="$4"
    if [[ ! "$database" =~ ^[A-Za-z0-9_.-]+$ ]]; then
        echo "ERROR: refusing unsafe database name in backup target list." >&2
        return 1
    fi
    if [[ -n "$tenant" && ! "$tenant" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]]; then
        echo "ERROR: refusing unsafe tenant identifier in backup target list." >&2
        return 1
    fi
    TARGET_KINDS+=("$kind")
    TARGET_DATABASES+=("$database")
    TARGET_TENANTS+=("$tenant")
    TARGET_STATUSES+=("$status")
    RESULT_OK+=("0")
    RESULT_ERROR+=("")
    RESULT_SCHEMA+=("")
    RESULT_SNAPSHOT+=("")
    RESULT_SHA+=("")
    RESULT_SIZE+=("0")
    RESULT_ARCHIVE+=("")
}

psql_query() {
    local database="$1" sql="$2"
    PGPASSWORD="${POSTGRES_PASSWORD}" "${COMPOSE[@]}" exec -e PGPASSWORD -T postgres \
        psql -U "${POSTGRES_USER}" -d "${database}" -At -v ON_ERROR_STOP=1 -c "${sql}"
}

# Fail-closed structural check of the opt-in external ledger: contiguous
# seq from 1, predecessor fingerprint chain from genesis, and a SHA-256
# fingerprint on every entry. Full chain/HMAC/OpenSSL signature checks run
# before any entry is trusted; a gap or broken link aborts discovery.
validate_external_ledger() {
    local file="$1" expected=1 line seq prev_fp fp
    local expected_prev="0000000000000000000000000000000000000000000000000000000000000000"
    local seq_re='"seq"[[:space:]]*:[[:space:]]*([0-9]+)'
    local prev_re='"previousFingerprint"[[:space:]]*:[[:space:]]*"([0-9a-fA-F]{64})"'
    local fingerprint_re='"fingerprint"[[:space:]]*:[[:space:]]*"([0-9a-fA-F]{64})"'
    while IFS= read -r line || [[ -n "${line}" ]]; do
        if [[ "${line}" =~ ^[[:space:]]*$ ]]; then
            continue
        fi
        if [[ ! "${line}" =~ ${seq_re} ]]; then
            echo "ERROR: external revocation ledger line has no sequence; refusing discovery." >&2
            return 1
        fi
        seq="${BASH_REMATCH[1]}"
        if (( seq != expected )); then
            echo "ERROR: external revocation ledger sequence gap at expected ${expected} (found ${seq}); refusing discovery." >&2
            return 1
        fi
        if [[ ! "${line}" =~ ${prev_re} ]]; then
            echo "ERROR: external revocation ledger line lacks a SHA-256 previousFingerprint; refusing discovery." >&2
            return 1
        fi
        prev_fp="${BASH_REMATCH[1],,}"
        if [[ "${prev_fp}" != "${expected_prev}" ]]; then
            echo "ERROR: external revocation ledger previousFingerprint chain mismatch at seq ${seq}; refusing discovery." >&2
            return 1
        fi
        if [[ ! "${line}" =~ ${fingerprint_re} ]]; then
            echo "ERROR: external revocation ledger line lacks a SHA-256 fingerprint; refusing discovery." >&2
            return 1
        fi
        fp="${BASH_REMATCH[1],,}"
        expected_prev="${fp}"
        expected=$((expected + 1))
    done < "${file}"
}

# True only when the ledger proves this exact tenant archive generation
# (and matching access generation when recorded) removed: kind
# OperationallyDeleted or BackupExpiryVerified. PurgeDecision alone never
# excludes a backup target, and access_generation is never conflated with
# archive_generation.
external_generation_proven_purged() {
    local want_tenant="$1" want_archive_gen="$2" want_access_gen="${3:-}" line tenant archive_gen access_gen kind
    local tenant_re='"tenantId"[[:space:]]*:[[:space:]]*"([^"]+)"'
    local archive_gen_re='"archiveGeneration"[[:space:]]*:[[:space:]]*([0-9]+)'
    local generation_re='"generation"[[:space:]]*:[[:space:]]*([0-9]+)'
    local access_gen_re='"accessGeneration"[[:space:]]*:[[:space:]]*([0-9]+)'
    local kind_re='"kind"[[:space:]]*:[[:space:]]*"([^"]+)"'
    [[ -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" ]] || return 1
    [[ -n "${want_archive_gen}" ]] || return 1
    while IFS= read -r line || [[ -n "${line}" ]]; do
        [[ "${line}" =~ ${tenant_re} ]] || continue
        tenant="${BASH_REMATCH[1]}"
        [[ "${tenant}" == "${want_tenant}" ]] || continue
        [[ "${line}" =~ ${kind_re} ]] || continue
        kind="${BASH_REMATCH[1]}"
        if [[ "${kind}" != "OperationallyDeleted" && "${kind}" != "BackupExpiryVerified" ]]; then
            continue
        fi
        if [[ "${line}" =~ ${archive_gen_re} ]]; then
            archive_gen="${BASH_REMATCH[1]}"
        elif [[ "${line}" =~ ${generation_re} ]]; then
            archive_gen="${BASH_REMATCH[1]}"
        else
            continue
        fi
        [[ "${archive_gen}" == "${want_archive_gen}" ]] || continue
        if [[ -n "${want_access_gen}" && "${line}" =~ ${access_gen_re} ]]; then
            access_gen="${BASH_REMATCH[1]}"
            [[ "${access_gen}" == "${want_access_gen}" ]] || continue
        fi
        return 0
    done < "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}"
    return 1
}

discover_targets() {
    if [[ -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" ]]; then
        local public_key="${PENCIL2_LEDGER_PUBLIC_KEY_FILE:-}"
        local signed_snapshot="${WORK_DIR}/ledger.verified.jsonl"
        local signed_sig="${WORK_DIR}/ledger.verified.jsonl.sig"
        if [[ "$public_key" != /* || ! -r "$public_key" ]] ||
            ! cp -- "$PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE" "$signed_snapshot" ||
            ! cp -- "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}.sig" "$signed_sig" ||
            ! openssl dgst -sha256 -verify "$public_key" -signature "$signed_sig" "$signed_snapshot" >/dev/null; then
            echo "ERROR: cannot authenticate external ledger snapshot; refusing discovery." >&2
            return 1
        fi
        PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE="$signed_snapshot"
        if ! validate_external_ledger "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}"; then
            return 1
        fi
    fi

    if [[ -n "${PENCIL2_BACKUP_DATABASES}" ]]; then
        local entry database
        local -a entries=()
        IFS=',' read -ra entries <<< "${PENCIL2_BACKUP_DATABASES}"
        if (( ${#entries[@]} == 0 )); then
            return 1
        fi
        for entry in "${entries[@]}"; do
            database="${entry//[[:space:]]/}"
            [[ -n "$database" ]] || continue
            if [[ "$database" == "${PENCIL2_REGISTRY_DATABASE}" && -n "${PENCIL2_REGISTRY_DATABASE}" ]]; then
                add_target registry "$database" "" "" || return 1
            else
                add_target school "$database" "" "" || return 1
            fi
        done
        (( ${#TARGET_DATABASES[@]} > 0 ))
        return $?
    fi

    if [[ -n "${PENCIL2_REGISTRY_DATABASE}" ]]; then
        local raw tenant database status access_generation archive_generation archive_status sql has_archives
        # Legacy query unchanged unless the external ledger is opted in;
        # ledger mode selects access_generation alongside the latest
        # director.archives generation/status so archive_generation and
        # access_generation stay explicitly separated and bound to the tenant.
        if [[ -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" ]]; then
            if ! has_archives="$(psql_query "${PENCIL2_REGISTRY_DATABASE}" "SELECT CASE WHEN to_regclass('director.archives') IS NOT NULL THEN 1 ELSE 0 END")"; then
                echo "ERROR: cannot inspect director.archives presence; backup coverage is unknown." >&2
                return 1
            fi
            has_archives="${has_archives//[[:space:]]/}"
            if [[ "${has_archives}" == "1" ]]; then
                sql="SELECT t.tenant_id::text || '|' || t.database_name || '|' || t.status || '|' || t.access_generation::text || '|' || COALESCE(a.generation::text, '') || '|' || COALESCE(a.status, '') FROM registry.tenants AS t LEFT JOIN LATERAL (SELECT ar.generation, ar.status FROM director.archives AS ar WHERE ar.tenant_id = t.tenant_id ORDER BY ar.generation DESC LIMIT 1) AS a ON true ORDER BY t.tenant_id"
            else
                sql="SELECT t.tenant_id::text || '|' || t.database_name || '|' || t.status || '|' || t.access_generation::text || '||' FROM registry.tenants AS t ORDER BY t.tenant_id"
            fi
        else
            sql="SELECT t.tenant_id::text || '|' || t.database_name || '|' || t.status FROM registry.tenants AS t ORDER BY t.tenant_id"
        fi
        if ! raw="$(psql_query "${PENCIL2_REGISTRY_DATABASE}" "${sql}")"; then
            echo "ERROR: cannot read registry.tenants; backup coverage is unknown." >&2
            return 1
        fi
        add_target registry "${PENCIL2_REGISTRY_DATABASE}" "" "" || return 1
        if [[ -n "$raw" ]]; then
            while IFS='|' read -r tenant database status access_generation archive_generation archive_status; do
                [[ -n "$database" ]] || continue
                if [[ "$status" == Archived && -n "${PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE}" ]] \
                    && [[ -n "$archive_generation" ]] \
                    && [[ "$archive_status" == "OperationallyDeleted" || "$archive_status" == "BackupExpiryVerified" ]] \
                    && external_generation_proven_purged "$tenant" "$archive_generation" "$access_generation"; then
                    echo "[$(date -u +%FT%TZ)] Skipping school target for tenant ${tenant}: proven-purged archive generation ${archive_generation} at access generation ${access_generation} (exclude-proven-purged-generation)."
                    continue
                fi
                add_target school "$database" "$tenant" "$status" || return 1
            done <<< "$raw"
        fi
        return 0
    fi

    add_target database "${POSTGRES_DB}" "" ""
}

if ! discover_targets; then
    echo "ERROR: backup target discovery failed; no target was reported successful." >&2
    exit 1
fi

schema_version_for() {
    local kind="$1" database="$2" sql output
    if [[ "$kind" == registry ]]; then
        sql="SELECT 'registry-tables-md5:' || md5(string_agg(table_name, ',' ORDER BY table_name)) FROM information_schema.tables WHERE table_schema = 'registry'"
    else
        sql='SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1'
    fi
    if ! output="$(psql_query "$database" "$sql")"; then
        return 1
    fi
    output="$(printf '%s' "$output" | tr -d '\r')"
    # One line only, from a single first row.
    output="${output%%$'\n'*}"
    [[ "$output" =~ ^[A-Za-z0-9:._-]+$ ]] || return 1
    printf '%s' "$output"
}

# Build pencil2.files.v1 for one tenant. Returns non-zero on a symlink in
# the permanent area, an unreadable file, or an unrepresentable path.
build_files_manifest() {
    local tenant="$1" out_file="$2"
    local tenant_json="null"
    if [[ -n "$tenant" ]]; then
        tenant_json="\"$tenant\""
    fi
    local tenant_n="${tenant//-/}"
    tenant_n="$(printf '%s' "$tenant_n" | tr '[:upper:]' '[:lower:]')"
    local tenant_dir=""
    if [[ -n "${PENCIL2_SCHOOL_STORAGE_ROOT}" && -n "$tenant" ]]; then
        tenant_dir="${PENCIL2_SCHOOL_STORAGE_ROOT}/${tenant_n}"
    fi

    {
        printf '{"schema":"pencil2.files.v1","tenantId":%s,"files":[' "$tenant_json"
    } > "$out_file" || return 1

    if [[ -z "$tenant_dir" || ! -d "$tenant_dir" ]]; then
        printf ']}\n' >> "$out_file" || return 1
        return 0
    fi

    local -a permanent_files=()
    local found
    while IFS= read -r -d '' found; do
        permanent_files+=("$found")
    done < <(find "$tenant_dir" \
        \( -name 'staged-uploads' -o -name 'import-previews' -o -name 'temp-outputs' \) -prune -o \
        -type f -print0 | LC_ALL=C sort -z)

    local link_count
    link_count="$(find "$tenant_dir" \
        \( -name 'staged-uploads' -o -name 'import-previews' -o -name 'temp-outputs' \) -prune -o \
        -type l -print | wc -l)"
    if [[ "${link_count//[[:space:]]/}" != "0" ]]; then
        echo "ERROR: symlink found in permanent tenant files; refusing manifest." >&2
        return 1
    fi

    local first=1 file rel size digest
    for file in "${permanent_files[@]}"; do
        rel="${file#"${tenant_dir}/"}"
        if [[ ! "$rel" =~ ^[A-Za-z0-9._/-]+$ || "$rel" == ../* || "$rel" == */../* || "$rel" == */.. || "$rel" == .. ]]; then
            echo "ERROR: permanent file path cannot be represented in the manifest." >&2
            return 1
        fi
        if ! size="$(stat -c '%s' -- "$file")"; then
            return 1
        fi
        if ! digest="$(sha256sum -- "$file" | awk '{print $1}')"; then
            return 1
        fi
        if (( first == 1 )); then
            first=0
        else
            printf ',' >> "$out_file" || return 1
        fi
        printf '{"id":"%s","size":%s,"sha256":"%s"}' "$rel" "$size" "$digest" >> "$out_file" || return 1
    done
    printf ']}\n' >> "$out_file" || return 1
}

record_target_result() {
    local index="$1" ok="$2" error_code="$3"
    RESULT_OK[$index]="$ok"
    RESULT_ERROR[$index]="$error_code"
    local tenant_json="null" status_json="null" error_json="null" schema_json="null" sha_json="null"
    if [[ -n "${TARGET_TENANTS[$index]}" ]]; then
        tenant_json="\"${TARGET_TENANTS[$index]}\""
    fi
    if [[ -n "${TARGET_STATUSES[$index]}" ]]; then
        status_json="\"$(json_escape "${TARGET_STATUSES[$index]}")\""
    fi
    if [[ -n "$error_code" ]]; then
        error_json="\"$error_code\""
    fi
    if [[ -n "${RESULT_SCHEMA[$index]}" ]]; then
        schema_json="\"$(json_escape "${RESULT_SCHEMA[$index]}")\""
    fi
    if [[ -n "${RESULT_SHA[$index]}" ]]; then
        sha_json="\"${RESULT_SHA[$index]}\""
    fi
    TARGET_EVIDENCE_JSON[$index]="$(printf '{"kind":"%s","tenantId":%s,"status":"%s","registryStatus":%s,"errorCode":%s,"schemaVersion":%s,"snapshotAtUtc":%s,"sha256":%s,"sizeBytes":%s}' \
        "${TARGET_KINDS[$index]}" "$tenant_json" \
        "$([[ "$ok" == 1 ]] && echo ok || echo failed)" \
        "$status_json" "$error_json" "$schema_json" \
        "$([[ -n "${RESULT_SNAPSHOT[$index]}" ]] && printf '"%s"' "${RESULT_SNAPSHOT[$index]}" || echo null)" \
        "$sha_json" "${RESULT_SIZE[$index]}")"
}

backup_one_local() {
    local index="$1"
    local kind="${TARGET_KINDS[$index]}" database="${TARGET_DATABASES[$index]}"
    local tenant="${TARGET_TENANTS[$index]}" status="${TARGET_STATUSES[$index]}"
    local target_dir="${WORK_DIR}/target-${index}"
    mkdir -m 700 "${target_dir}" || { record_target_result "$index" 0 publish-failed; return 1; }

    local schema_version
    if ! schema_version="$(schema_version_for "$kind" "$database")"; then
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (schema-version-unavailable)" >&2
        record_target_result "$index" 0 schema-version-unavailable
        return 1
    fi
    RESULT_SCHEMA[$index]="$schema_version"

    local timestamp snapshot archive_name
    timestamp="$(date -u +%Y%m%dT%H%M%S.%NZ)"
    snapshot="$(printf '%s-%s-%sT%s:%s:%sZ' "${timestamp:0:4}" "${timestamp:4:2}" "${timestamp:6:2}" "${timestamp:9:2}" "${timestamp:11:2}" "${timestamp:13:2}")"
    RESULT_SNAPSHOT[$index]="$snapshot"
    archive_name="pencil2_${database}_${timestamp}.dump.age"
    local tmp_archive="${target_dir}/${archive_name}"
    local tmp_files="${target_dir}/${archive_name}.files.json"

    echo "[$(date -u +%FT%TZ)] Starting encrypted pg_dump for ${kind} database '${database}'..."
    # Stream custom-format dump directly into age encryption so plaintext never
    # lands on disk. `set -o pipefail` ensures pg_dump failures abort this target.
    if ! PGPASSWORD="${POSTGRES_PASSWORD}" "${COMPOSE[@]}" exec -e PGPASSWORD -T postgres \
        pg_dump -U "${POSTGRES_USER}" -d "${database}" -Fc --no-owner --no-privileges \
        | age -r "${AGE_RECIPIENT}" -o "${tmp_archive}"; then
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (dump-failed)" >&2
        record_target_result "$index" 0 dump-failed
        return 1
    fi
    if [[ ! -s "${tmp_archive}" ]]; then
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (empty-archive)" >&2
        record_target_result "$index" 0 empty-archive
        return 1
    fi

    local digest size files_sha256
    if ! digest="$(cd "${target_dir}" && sha256sum "${archive_name}" | awk '{print $1}')"; then
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (checksum-failed)" >&2
        record_target_result "$index" 0 checksum-failed
        return 1
    fi
    (
        cd "${target_dir}"
        sha256sum "${archive_name}" > "${archive_name}.sha256"
    ) || {
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (checksum-failed)" >&2
        record_target_result "$index" 0 checksum-failed
        return 1
    }

    if ! build_files_manifest "$tenant" "$tmp_files"; then
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (files-manifest-failed)" >&2
        record_target_result "$index" 0 files-manifest-failed
        return 1
    fi
    files_sha256="$(sha256sum -- "$tmp_files" | awk '{print $1}')"
    size="$(wc -c < "${tmp_archive}")"
    size="${size//[[:space:]]/}"

    local tenant_json="null" status_json="null"
    if [[ -n "$tenant" ]]; then
        tenant_json="\"$tenant\""
    fi
    if [[ -n "$status" ]]; then
        status_json="\"$(json_escape "$status")\""
    fi
    local meta_file="${target_dir}/${archive_name}.meta.json"
    if ! printf '{"schema":"pencil2.backup-target.v1","database":"%s","kind":"%s","tenantId":%s,"status":%s,"schemaVersion":"%s","snapshotAtUtc":"%s","sha256":"%s","sizeBytes":%s,"filesManifest":"%s","filesManifestSha256":"%s"}\n' \
        "$database" "$kind" "$tenant_json" "$status_json" \
        "$(json_escape "$schema_version")" "$snapshot" "$digest" "$size" \
        "${archive_name}.files.json" "$files_sha256" > "$meta_file"; then
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (publish-failed)" >&2
        record_target_result "$index" 0 publish-failed
        return 1
    fi

    # Publish this target only when every local artefact is complete, so a
    # healthy sibling copy is never mixed with a half-written failed one.
    if ! mv -T "${tmp_archive}" "${BACKUP_DIR}/${archive_name}" ||
        ! mv -T "${tmp_archive}.sha256" "${BACKUP_DIR}/${archive_name}.sha256" ||
        ! mv -T "$meta_file" "${BACKUP_DIR}/${archive_name}.meta.json" ||
        ! mv -T "$tmp_files" "${BACKUP_DIR}/${archive_name}.files.json"; then
        echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': FAILED (publish-failed)" >&2
        record_target_result "$index" 0 publish-failed
        return 1
    fi

    RESULT_SHA[$index]="$digest"
    RESULT_SIZE[$index]="$size"
    RESULT_ARCHIVE[$index]="${BACKUP_DIR}/${archive_name}"
    record_target_result "$index" 1 ""
    echo "[$(date -u +%FT%TZ)] Target ${kind} database '${database}': OK (${archive_name}, ${size} bytes, schema ${schema_version})"
    return 0
}

verify_offsite_pair() {
    local archive_path="$1"
    local manifest_path="$2"
    local meta_path="$3"
    local files_path="$4"
    local offsite_dir="$5"
    local archive_base
    archive_base="$(basename "${archive_path}")"

    cmp -s "${manifest_path}" "${offsite_dir}/${archive_base}.sha256" || {
        echo "ERROR: off-host manifest differs from the local manifest." >&2
        return 1
    }
    cmp -s "${meta_path}" "${offsite_dir}/${archive_base}.meta.json" || {
        echo "ERROR: off-host sidecar differs from the local sidecar." >&2
        return 1
    }
    cmp -s "${files_path}" "${offsite_dir}/${archive_base}.files.json" || {
        echo "ERROR: off-host files manifest differs from the local files manifest." >&2
        return 1
    }
    (
        cd "${offsite_dir}"
        sha256sum -c "${archive_base}.sha256"
    )
}

sync_one_offsite() {
    local index="$1"
    local archive_path="${RESULT_ARCHIVE[$index]}"
    local manifest_path="${archive_path}.sha256"
    local meta_path="${archive_path}.meta.json"
    local files_path="${archive_path}.files.json"
    local archive_base
    archive_base="$(basename "${archive_path}")"
    local offsite_dir="${WORK_DIR}/offsite-${index}"

    case "${MOROCCO_SYNC_MODE}" in
        none)
            echo "[$(date -u +%FT%TZ)] Offsite sync skipped only because this is STAGING_SYNTHETIC_ONLY=1."
            return 0
            ;;
        oci)
            # DATA SOVEREIGNTY: Strictly pinned to Oracle Cloud af-casablanca-1 (Morocco).
            # NEVER change --region to a non-Moroccan region.
            local name
            for name in "${archive_base}" "${archive_base}.sha256" "${archive_base}.meta.json" "${archive_base}.files.json"; do
                if ! oci os object put \
                    --region af-casablanca-1 \
                    --namespace "${OCI_CASABLANCA_NAMESPACE}" \
                    --bucket-name "${OCI_CASABLANCA_BUCKET}" \
                    --name "${name}" \
                    --file "${BACKUP_DIR}/${name}" \
                    --force; then
                    return 1
                fi
            done
            mkdir -m 700 "${offsite_dir}" || return 1
            for name in "${archive_base}" "${archive_base}.sha256" "${archive_base}.meta.json" "${archive_base}.files.json"; do
                if ! oci os object get \
                    --region af-casablanca-1 \
                    --namespace "${OCI_CASABLANCA_NAMESPACE}" \
                    --bucket-name "${OCI_CASABLANCA_BUCKET}" \
                    --name "${name}" \
                    --file "${offsite_dir}/${name}"; then
                    return 1
                fi
            done
            verify_offsite_pair "${archive_path}" "${manifest_path}" "${meta_path}" "${files_path}" "${offsite_dir}" || return 1
            echo "[$(date -u +%FT%TZ)] Synced and reverified encrypted backup in OCI af-casablanca-1 bucket '${OCI_CASABLANCA_BUCKET}'."
            ;;
        lan_mirror)
            # Encrypted mirror to on-premises school LAN server inside Morocco (e.g. over WireGuard/SSH).
            local -a mirror=(rsync -azs -e 'ssh -o BatchMode=yes -o StrictHostKeyChecking=yes')
            if ! "${mirror[@]}" --chmod=F600 "${archive_path}" "${manifest_path}" "${SCHOOL_MIRROR_TARGET%/}/"; then
                return 1
            fi
            if ! "${mirror[@]}" --chmod=F600 "${meta_path}" "${files_path}" "${SCHOOL_MIRROR_TARGET%/}/"; then
                return 1
            fi
            mkdir -m 700 "${offsite_dir}" || return 1
            if ! "${mirror[@]}" "${SCHOOL_MIRROR_TARGET%/}/${archive_base}" "${offsite_dir}/"; then
                return 1
            fi
            if ! "${mirror[@]}" "${SCHOOL_MIRROR_TARGET%/}/${archive_base}.sha256" "${offsite_dir}/"; then
                return 1
            fi
            if ! "${mirror[@]}" "${SCHOOL_MIRROR_TARGET%/}/${archive_base}.meta.json" "${offsite_dir}/"; then
                return 1
            fi
            if ! "${mirror[@]}" "${SCHOOL_MIRROR_TARGET%/}/${archive_base}.files.json" "${offsite_dir}/"; then
                return 1
            fi
            verify_offsite_pair "${archive_path}" "${manifest_path}" "${meta_path}" "${files_path}" "${offsite_dir}" || return 1
            echo "[$(date -u +%FT%TZ)] Synced and reverified encrypted backup at school LAN mirror '${SCHOOL_MIRROR_TARGET}'."
            ;;
    esac
}

prune_one_target() {
    local database="$1"
    find "${BACKUP_DIR}" -maxdepth 1 -type f \
        \( -name "pencil2_${database}_*.dump.age" \
        -o -name "pencil2_${database}_*.dump.age.sha256" \
        -o -name "pencil2_${database}_*.dump.age.meta.json" \
        -o -name "pencil2_${database}_*.dump.age.files.json" \) \
        -mtime "+${BACKUP_RETENTION_DAYS}" -delete
}

# ---------------------------------------------------------------------------
# Run every target independently; aggregates only claim full success when
# every target succeeded at that stage.
# ---------------------------------------------------------------------------

local_failures=0
external_failures=0
retention_failures=0
TOTAL_VERIFIED_BYTES=0
verified_at=""

for index in "${!TARGET_DATABASES[@]}"; do
    if ! backup_one_local "$index"; then
        local_failures=$((local_failures + 1))
    fi
done

if (( local_failures == 0 )); then
    record_evidence local ok
else
    record_evidence local failed
fi
LOCAL_PUBLISHED=1
publish_backup_targets || echo "WARNING: cannot publish per-target backup evidence." >&2

stage=external
if [[ "${MOROCCO_SYNC_MODE}" != none ]]; then
    declare -a EXTERNAL_OK=()
    for index in "${!TARGET_DATABASES[@]}"; do
        EXTERNAL_OK[$index]="0"
        [[ "${RESULT_OK[$index]}" == 1 ]] || continue
        if sync_one_offsite "$index"; then
            EXTERNAL_OK[$index]="1"
            TOTAL_VERIFIED_BYTES=$((TOTAL_VERIFIED_BYTES + RESULT_SIZE[$index]))
        else
            external_failures=$((external_failures + 1))
            echo "[$(date -u +%FT%TZ)] Target ${TARGET_KINDS[$index]} database '${TARGET_DATABASES[$index]}': off-host sync FAILED" >&2
            # Refresh this target's published outcome for the evidence file.
            local saved_error="${RESULT_ERROR[$index]}"
            record_target_result "$index" 0 sync-failed
            RESULT_ERROR[$index]="${RESULT_ERROR[$index]:-$saved_error}"
        fi
    done
    if (( local_failures == 0 && external_failures == 0 )); then
        record_evidence external ok
    else
        record_evidence external failed
    fi
    EXTERNAL_PUBLISHED=1
    publish_backup_targets || echo "WARNING: cannot publish per-target backup evidence." >&2
    if (( local_failures == 0 && external_failures == 0 )); then
        verified_at="$(date -u +%FT%TZ)"
        if publish_evidence last-external-success ok "$verified_at"; then
            publish_recovery_metrics || echo "WARNING: cannot publish recovery metrics." >&2
            publish_backup_policy || echo "WARNING: cannot publish backup policy evidence." >&2
        else
            echo "WARNING: cannot publish last-external-success monitoring evidence." >&2
        fi
    fi
else
    declare -a EXTERNAL_OK=()
    for index in "${!TARGET_DATABASES[@]}"; do
        # Synthetic mode has no off-host stage; local success is the gate
        # for retention below.
        EXTERNAL_OK[$index]="${RESULT_OK[$index]}"
    done
fi

stage=retention
# Rotate a target's local archives only after that target's selected
# off-host copy verified (in synthetic "none" mode: after its local copy).
for index in "${!TARGET_DATABASES[@]}"; do
    if [[ "${RESULT_OK[$index]}" == 1 && "${EXTERNAL_OK[$index]:-0}" == 1 ]]; then
        if ! prune_one_target "${TARGET_DATABASES[$index]}"; then
            retention_failures=$((retention_failures + 1))
            echo "[$(date -u +%FT%TZ)] Target ${TARGET_KINDS[$index]} database '${TARGET_DATABASES[$index]}': retention FAILED" >&2
        fi
    fi
done

if (( local_failures > 0 || external_failures > 0 || retention_failures > 0 )); then
    echo "[$(date -u +%FT%TZ)] Backup completed with failures: local=${local_failures} external=${external_failures} retention=${retention_failures} (healthy target copies above remain published)." >&2
    exit 1
fi

echo "[$(date -u +%FT%TZ)] Backup completed successfully for ${#TARGET_DATABASES[@]} target(s)."
