#!/usr/bin/env bash
# Encrypted PostgreSQL backup for Pencil2.
# - Streams `pg_dump -Fc` directly into `age` (no unencrypted dump touches disk).
# - Generates SHA-256 manifest, rotates local archives (>14 days), and invokes
#   a Morocco-sovereign offsite sync hook (OCI af-casablanca-1 or school LAN).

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

cd "${DEPLOY_DIR}"

# Only aggregate status leaves the backup directory. The operator provisions a
# separate private directory, never the archive volume, for read-only consumers.
evidence_dir="${PENCIL2_MONITORING_DIR:-}"
started_at="$(date -u +%FT%TZ)"
stage=local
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

# Only publish size and duration after the off-site copy has been downloaded and verified.
# pg_dump does not report its exact snapshot timestamp. Never substitute verification time.
publish_recovery_metrics() {
    [[ -n "$evidence_dir" ]] || return 0
    local temp bytes elapsed
    bytes="$(wc -c < "$FINAL_ARCHIVE")" || return 1
    elapsed=$((SECONDS - backup_start_seconds))
    temp="$(mktemp "${evidence_dir}/.recovery.XXXXXXXX")" || return 1
    if printf '{"schema":"pencil2.recovery.v2","measuredAtUtc":"%s","backupSizeBytes":%s,"backupDurationSeconds":%s,"backupStartedAtUtc":"%s"}\n' \
        "$verified_at" "$bytes" "$elapsed" "$started_at" > "$temp" &&
        chmod 640 "$temp" && mv -fT "$temp" "${evidence_dir}/recovery-v2.json"; then
        return 0
    fi
    rm -f -- "$temp"
    return 1
}

finish_backup() {
    local result=$?
    if (( result != 0 )); then
        if [[ "$stage" == local || "$stage" == external ]]; then
            record_evidence "$stage" failed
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

for cmd in docker age sha256sum find mktemp cmp flock; do
    if ! command -v "${cmd}" >/dev/null 2>&1; then
        echo "ERROR: required command not found: ${cmd}" >&2
        exit 1
    fi
done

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

TIMESTAMP="$(date -u +%Y%m%dT%H%M%S.%NZ)"
ARCHIVE_NAME="pencil2_${POSTGRES_DB}_${TIMESTAMP}.dump.age"
TMP_ARCHIVE="${WORK_DIR}/${ARCHIVE_NAME}"
FINAL_ARCHIVE="${BACKUP_DIR}/${ARCHIVE_NAME}"
FINAL_MANIFEST="${FINAL_ARCHIVE}.sha256"

echo "[$(date -u +%FT%TZ)] Starting encrypted pg_dump for database '${POSTGRES_DB}'..."

# Stream custom-format dump directly into age encryption so plaintext never
# lands on disk. `set -o pipefail` ensures pg_dump failures abort immediately.
PGPASSWORD="${POSTGRES_PASSWORD}" "${COMPOSE[@]}" exec -e PGPASSWORD -T postgres \
    pg_dump -U "${POSTGRES_USER}" -d "${POSTGRES_DB}" -Fc --no-owner --no-privileges \
    | age -r "${AGE_RECIPIENT}" -o "${TMP_ARCHIVE}"

if [[ ! -s "${TMP_ARCHIVE}" ]]; then
    echo "ERROR: encrypted backup archive is empty: ${TMP_ARCHIVE}" >&2
    exit 1
fi

(
    cd "${WORK_DIR}"
    sha256sum "${ARCHIVE_NAME}" > "${ARCHIVE_NAME}.sha256"
    sha256sum -c "${ARCHIVE_NAME}.sha256"
)
mv -T "${TMP_ARCHIVE}" "${FINAL_ARCHIVE}"
mv -T "${TMP_ARCHIVE}.sha256" "${FINAL_MANIFEST}"
record_evidence local ok
stage=external

echo "[$(date -u +%FT%TZ)] Created ${FINAL_ARCHIVE} ($(wc -c < "${FINAL_ARCHIVE}") bytes)"

verify_offsite_pair() {
    local archive_path="$1"
    local manifest_path="$2"
    local offsite_dir="$3"
    local archive_base
    archive_base="$(basename "${archive_path}")"

    cmp -s "${manifest_path}" "${offsite_dir}/${archive_base}.sha256" || {
        echo "ERROR: off-host manifest differs from the local manifest." >&2
        return 1
    }
    (
        cd "${offsite_dir}"
        sha256sum -c "${archive_base}.sha256"
    )
}

sync_morocco_offsite() {
    local archive_path="$1"
    local manifest_path="$2"
    local archive_base
    archive_base="$(basename "${archive_path}")"

    case "${MOROCCO_SYNC_MODE}" in
        none)
            echo "[$(date -u +%FT%TZ)] Offsite sync skipped only because this is STAGING_SYNTHETIC_ONLY=1."
            ;;
        oci)
            # DATA SOVEREIGNTY: Strictly pinned to Oracle Cloud af-casablanca-1 (Morocco).
            # NEVER change --region to a non-Moroccan region.
            oci os object put \
                --region af-casablanca-1 \
                --namespace "${OCI_CASABLANCA_NAMESPACE}" \
                --bucket-name "${OCI_CASABLANCA_BUCKET}" \
                --name "${archive_base}" \
                --file "${archive_path}" \
                --force
            oci os object put \
                --region af-casablanca-1 \
                --namespace "${OCI_CASABLANCA_NAMESPACE}" \
                --bucket-name "${OCI_CASABLANCA_BUCKET}" \
                --name "${archive_base}.sha256" \
                --file "${manifest_path}" \
                --force
            local offsite_dir="${WORK_DIR}/offsite"
            mkdir -m 700 "${offsite_dir}"
            oci os object get \
                --region af-casablanca-1 \
                --namespace "${OCI_CASABLANCA_NAMESPACE}" \
                --bucket-name "${OCI_CASABLANCA_BUCKET}" \
                --name "${archive_base}" \
                --file "${offsite_dir}/${archive_base}"
            oci os object get \
                --region af-casablanca-1 \
                --namespace "${OCI_CASABLANCA_NAMESPACE}" \
                --bucket-name "${OCI_CASABLANCA_BUCKET}" \
                --name "${archive_base}.sha256" \
                --file "${offsite_dir}/${archive_base}.sha256"
            verify_offsite_pair "${archive_path}" "${manifest_path}" "${offsite_dir}"
            echo "[$(date -u +%FT%TZ)] Synced and reverified encrypted backup in OCI af-casablanca-1 bucket '${OCI_CASABLANCA_BUCKET}'."
            ;;
        lan_mirror)
            # Encrypted mirror to on-premises school LAN server inside Morocco (e.g. over WireGuard/SSH).
            local -a mirror=(rsync -azs -e 'ssh -o BatchMode=yes -o StrictHostKeyChecking=yes')
            "${mirror[@]}" --chmod=F600 "${archive_path}" "${manifest_path}" "${SCHOOL_MIRROR_TARGET%/}/"
            local offsite_dir="${WORK_DIR}/offsite"
            mkdir -m 700 "${offsite_dir}"
            "${mirror[@]}" "${SCHOOL_MIRROR_TARGET%/}/${archive_base}" "${offsite_dir}/"
            "${mirror[@]}" "${SCHOOL_MIRROR_TARGET%/}/${archive_base}.sha256" "${offsite_dir}/"
            verify_offsite_pair "${archive_path}" "${manifest_path}" "${offsite_dir}"
            echo "[$(date -u +%FT%TZ)] Synced and reverified encrypted backup at school LAN mirror '${SCHOOL_MIRROR_TARGET}'."
            ;;
    esac
}

sync_morocco_offsite "${FINAL_ARCHIVE}" "${FINAL_MANIFEST}"
stage=retention
if [[ "${MOROCCO_SYNC_MODE}" != none ]]; then
    record_evidence external ok
    verified_at="$(date -u +%FT%TZ)"
    if publish_evidence last-external-success ok "$verified_at"; then
        publish_recovery_metrics || echo "WARNING: cannot publish recovery metrics." >&2
        publish_backup_policy || echo "WARNING: cannot publish backup policy evidence." >&2
    else
        echo "WARNING: cannot publish last-external-success monitoring evidence." >&2
    fi
fi

# Rotate local archives only after the selected off-host copy verifies. A failed
# transfer leaves retention unchanged and the backup command exits non-zero.
find "${BACKUP_DIR}" -maxdepth 1 -type f \
    \( -name "pencil2_${POSTGRES_DB}_*.dump.age" -o -name "pencil2_${POSTGRES_DB}_*.dump.age.sha256" \) \
    -mtime "+${BACKUP_RETENTION_DAYS}" -delete

echo "[$(date -u +%FT%TZ)] Backup completed successfully."
