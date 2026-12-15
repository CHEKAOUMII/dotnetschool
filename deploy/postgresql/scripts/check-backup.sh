#!/usr/bin/env bash
# Check local encrypted PostgreSQL backups without loading deployment settings.
#
# One --database may be given per target (repeat the flag, or comma-separate
# the values); every database is checked independently and the worst status
# wins, so one bad target never hides the result of the others. When a
# pencil2_<db>_<ts>.dump.age.meta.json sidecar (pencil2.backup-target.v1,
# written by backup.sh) sits next to the latest archive it is validated:
# database, snapshot time, archive SHA-256, and the files manifest it
# references (presence and its own SHA-256). Legacy archives without a
# sidecar keep the previous manifest-only behaviour. With --storage-root,
# each permanent file listed in the files manifest is additionally
# verified (present, regular, size and SHA-256) under
# <storage-root>/<tenantId-N>/.
set -euo pipefail
export LC_ALL=C TZ=UTC

usage() {
    cat <<'EOF'
Usage: bash check-backup.sh --database NAME[,NAME...] [--database NAME ...]
                             [--backup-dir PATH] [--max-age-hours HOURS]
                             [--storage-root PATH]
Defaults: /var/backups/pencil2 and 25 hours (daily schedule with jitter).
Exit 0: local checks passed. 1: a check failed. 2: usage error or check unavailable.
EOF
}

databases=()
backup_dir=/var/backups/pencil2
max_age_hours=25
storage_root=''
while (( $# > 0 )); do
    case "$1" in
        -h|--help) usage; exit 0 ;;
        --database|--backup-dir|--max-age-hours|--storage-root)
            if (( $# < 2 )); then
                usage >&2
                exit 2
            fi
            case "$1" in
                --database)
                    IFS=',' read -ra requested <<< "$2"
                    for name in "${requested[@]}"; do
                        name="${name//[[:space:]]/}"
                        if [[ -n "$name" ]]; then
                            databases+=("$name")
                        fi
                    done
                    ;;
                --backup-dir) backup_dir="$2" ;;
                --max-age-hours) max_age_hours="$2" ;;
                --storage-root) storage_root="$2" ;;
            esac
            shift 2
            ;;
        *) usage >&2; exit 2 ;;
    esac
done
if (( ${#databases[@]} == 0 )) || [[ -z "$backup_dir" || ! "$max_age_hours" =~ ^[1-9][0-9]{0,5}$ ]]; then
    usage >&2
    exit 2
fi
for database in "${databases[@]}"; do
    if [[ ! "$database" =~ ^[a-zA-Z0-9_.-]+$ ]]; then
        usage >&2
        exit 2
    fi
done

read_unit_properties() {
    local -n properties="$1"
    local unit="$2" selected="$3" output key value
    if ! output=$(systemctl --system --no-pager show --all --property="$selected" -- "$unit"); then
        printf 'UNKNOWN: systemctl could not read %s.\n' "$unit" >&2
        return 2
    fi
    while IFS='=' read -r key value; do
        if [[ "$key" =~ ^[A-Za-z]+$ ]]; then
            properties["$key"]="$value"
        fi
    done <<< "$output"
}

check_timer() {
    local -A timer=()
    read_unit_properties timer pencil2-backup.timer 'LoadState,UnitFileState,ActiveState,NextElapseUSecRealtime' || return $?
    local enabled="${timer[UnitFileState]:-unknown}"
    local active="${timer[ActiveState]:-unknown}"
    local next="${timer[NextElapseUSecRealtime]:-unknown}"
    printf 'Timer: enabled state=%s, active state=%s, next run (UTC)=%s\n' "$enabled" "$active" "$next"
    if [[ -z "${timer[LoadState]:-}" ]]; then
        echo 'UNKNOWN: timer load state is unavailable.' >&2
        return 2
    fi
    if [[ "${timer[LoadState]}" != loaded ]]; then
        echo 'FAIL: pencil2-backup.timer is not loaded.' >&2
        return 1
    fi
    if [[ "$enabled" == unknown || "$active" == unknown ]]; then
        echo 'UNKNOWN: timer enablement or activity is unavailable.' >&2
        return 2
    fi
    if [[ "$enabled" != enabled || "$active" != active ]]; then
        echo 'FAIL: timer must be persistently enabled and active.' >&2
        return 1
    fi
    if [[ "$next" == unknown || "$next" == n/a || "$next" == 0 ]]; then
        echo 'UNKNOWN: timer has no reported next calendar run.' >&2
        return 2
    fi
}

check_service() {
    local -A service=()
    read_unit_properties service pencil2-backup.service 'LoadState,ActiveState,Result,ExecMainCode,ExecMainStatus,ExecMainExitTimestamp' || return $?
    local result="${service[Result]:-unknown}"
    local finished="${service[ExecMainExitTimestamp]:-unknown}"
    printf 'Service: result=%s, main exit code=%s, status=%s, main exit time (UTC)=%s\n' \
        "$result" "${service[ExecMainCode]:-unknown}" "${service[ExecMainStatus]:-unknown}" "$finished"
    if [[ -z "${service[LoadState]:-}" ]]; then
        echo 'UNKNOWN: service load state is unavailable.' >&2
        return 2
    fi
    if [[ "$result" != unknown && "$result" != success ]]; then
        echo 'FAIL: backup service reports an unsuccessful result.' >&2
        return 1
    fi
    # systemd can report Result=success before a oneshot has ever completed.
    # ExecMainCode=1 is CLD_EXITED. Require evidence of a completed exit 0.
    if [[ "$result" != success || "${service[ActiveState]:-}" != inactive ||
        "${service[ExecMainCode]:-}" != 1 || "${service[ExecMainStatus]:-}" != 0 ||
        "$finished" == unknown || "$finished" == n/a || "$finished" == 0 ]]; then
        echo 'UNKNOWN: systemd has no confirmed successful completion for the idle backup service.' >&2
        return 2
    fi
}

# Extract one string field from the single-line JSON sidecars written by
# backup.sh. Values produced there are validated against strict character
# classes by the callers, so a plain pattern extraction is sufficient.
sidecar_field() {
    local file="$1" field="$2"
    sed -n "s/.*\"${field}\":\"\([^\"]*\)\".*/\1/p" -- "$file" | head -n 1
}

check_files_manifest_content() {
    local manifest="$1" tenant_id="$2"
    local tenant_n="${tenant_id//-/}"
    tenant_n="$(printf '%s' "$tenant_n" | tr '[:upper:]' '[:lower:]')"
    if [[ ! "$tenant_n" =~ ^[0-9a-f]{32}$ ]]; then
        echo 'FAIL: sidecar tenantId cannot be mapped to a storage directory.' >&2
        return 1
    fi
    local entries entry id size expected actual actual_size
    entries="$(grep -o '"id":"[^"]*","size":[0-9]*,"sha256":"[0-9a-fA-F]*"' -- "$manifest" || true)"
    if [[ -z "$entries" ]]; then
        printf 'Permanent files: none listed in the manifest.\n'
        return 0
    fi
    while IFS= read -r entry; do
        id="$(printf '%s' "$entry" | sed -n 's/.*"id":"\([^"]*\)".*/\1/p')"
        size="$(printf '%s' "$entry" | sed -n 's/.*"size":\([0-9]*\).*/\1/p')"
        expected="$(printf '%s' "$entry" | sed -n 's/.*"sha256":"\([^"]*\)".*/\1/p')"
        if [[ -z "$id" || "$id" == /* || "$id" == ../* || "$id" == */../* || "$id" == */.. || "$id" == .. ]]; then
            echo 'FAIL: permanent file id in the manifest is not a safe relative path.' >&2
            return 1
        fi
        local target="${storage_root}/${tenant_n}/${id}"
        if [[ -L "$target" || ! -f "$target" ]]; then
            printf 'FAIL: permanent file %s is missing from storage.\n' "$id" >&2
            return 1
        fi
        actual_size="$(stat -c '%s' -- "$target")" || {
            printf 'UNKNOWN: cannot stat permanent file %s.\n' "$id" >&2
            return 2
        }
        actual="$(sha256sum --binary < "$target")" || {
            printf 'UNKNOWN: cannot read permanent file %s.\n' "$id" >&2
            return 2
        }
        if [[ "$actual_size" != "$size" || "${actual%% *}" != "$expected" ]]; then
            printf 'FAIL: permanent file %s size or SHA-256 differs from the manifest.\n' "$id" >&2
            return 1
        fi
    done <<< "$entries"
    printf 'Permanent files: manifest entries verified against storage.\n'
}

check_sidecar() {
    local archive_path="$1" database="$2" checksum="$3" expected_snapshot="$4"
    local meta="${archive_path}.meta.json"
    if [[ -L "$meta" ]] || { [[ -e "$meta" ]] && [[ ! -f "$meta" ]]; }; then
        echo 'FAIL: backup sidecar is not a regular file.' >&2
        return 1
    fi
    if [[ ! -f "$meta" ]]; then
        printf 'Sidecar: absent (legacy archive; manifest-only checks apply).\n'
        return 0
    fi
    if [[ ! -r "$meta" ]]; then
        echo 'UNKNOWN: cannot read the backup sidecar.' >&2
        return 2
    fi

    local meta_schema meta_database meta_sha meta_snapshot meta_version
    local meta_tenant meta_files_name meta_files_sha
    meta_schema="$(sidecar_field "$meta" schema)"
    meta_database="$(sidecar_field "$meta" database)"
    meta_sha="$(sidecar_field "$meta" sha256)"
    meta_snapshot="$(sidecar_field "$meta" snapshotAtUtc)"
    meta_version="$(sidecar_field "$meta" schemaVersion)"
    meta_tenant="$(sidecar_field "$meta" tenantId)"
    meta_files_name="$(sidecar_field "$meta" filesManifest)"
    meta_files_sha="$(sidecar_field "$meta" filesManifestSha256)"

    if [[ "$meta_schema" != 'pencil2.backup-target.v1' ]]; then
        echo 'FAIL: backup sidecar schema is not pencil2.backup-target.v1.' >&2
        return 1
    fi
    if [[ "$meta_database" != "$database" ]]; then
        echo 'FAIL: backup sidecar database differs from the requested database.' >&2
        return 1
    fi
    if [[ -z "$meta_version" || "$meta_version" =~ [^A-Za-z0-9:._-] ]]; then
        echo 'FAIL: backup sidecar schemaVersion is missing or unsafe.' >&2
        return 1
    fi
    if [[ "$meta_snapshot" != "$expected_snapshot" ]]; then
        echo 'FAIL: backup sidecar snapshotAtUtc differs from the archive filename timestamp.' >&2
        return 1
    fi
    if [[ "$meta_sha" != "$checksum" ]]; then
        echo 'FAIL: backup sidecar SHA-256 differs from the archive checksum.' >&2
        return 1
    fi
    printf 'Sidecar: database=%s, schemaVersion=%s, snapshotAtUtc=%s\n' \
        "$meta_database" "$meta_version" "$meta_snapshot"

    if [[ -z "$meta_files_name" || "$meta_files_name" != "$(basename "${archive_path}").files.json" ]]; then
        echo 'FAIL: backup sidecar filesManifest does not name this archive files manifest.' >&2
        return 1
    fi
    local files_path="${backup_dir}/${meta_files_name}"
    if [[ -L "$files_path" || ! -f "$files_path" ]]; then
        echo 'FAIL: files manifest referenced by the sidecar is missing.' >&2
        return 1
    fi
    local files_schema files_actual
    files_schema="$(sidecar_field "$files_path" schema)"
    if [[ "$files_schema" != 'pencil2.files.v1' ]]; then
        echo 'FAIL: files manifest schema is not pencil2.files.v1.' >&2
        return 1
    fi
    files_actual="$(sha256sum --binary < "$files_path")" || {
        echo 'UNKNOWN: cannot read the files manifest.' >&2
        return 2
    }
    if [[ "${files_actual%% *}" != "$meta_files_sha" ]]; then
        echo 'FAIL: files manifest SHA-256 differs from the sidecar.' >&2
        return 1
    fi
    printf 'Files manifest: present and matches the sidecar SHA-256.\n'

    if [[ -n "$storage_root" ]]; then
        if [[ -z "$meta_tenant" ]]; then
            echo 'FAIL: sidecar has no tenantId to verify permanent files against storage.' >&2
            return 1
        fi
        local files_tenant
        files_tenant="$(sidecar_field "$files_path" tenantId)"
        if [[ "$files_tenant" != "$meta_tenant" ]]; then
            echo 'FAIL: files manifest tenantId differs from the sidecar.' >&2
            return 1
        fi
        check_files_manifest_content "$files_path" "$meta_tenant" || return $?
    fi
}

check_archive() {
    local database="$1"
    if [[ ! -d "$backup_dir" || ! -r "$backup_dir" || ! -x "$backup_dir" ]]; then
        printf 'UNKNOWN: cannot read or search backup directory %q.\n' "$backup_dir" >&2
        return 2
    fi

    local prefix="pencil2_${database}_"
    local timestamp_pattern='^([0-9]{8}T[0-9]{6})(\.([0-9]{9}))?Z$'
    local entry archive stamp sort_key latest='' latest_key='' latest_time=''
    shopt -s nullglob
    # Consider both halves so an incomplete newer publication cannot be skipped.
    for entry in "$backup_dir"/"$prefix"*.dump.age "$backup_dir"/"$prefix"*.dump.age.sha256; do
        archive="${entry##*/}"
        archive="${archive%.sha256}"
        stamp="${archive#"$prefix"}"
        stamp="${stamp%.dump.age}"
        if [[ "$stamp" =~ $timestamp_pattern ]]; then
            # Older backups omit the fractional second. Sort both formats together.
            sort_key="${BASH_REMATCH[1]}.${BASH_REMATCH[3]:-000000000}:$stamp"
            if [[ "$sort_key" > "$latest_key" ]]; then
                latest="$archive"
                latest_key="$sort_key"
                latest_time="${BASH_REMATCH[1]}"
            fi
        fi
    done
    if [[ -z "$latest" ]]; then
        printf 'FAIL: no timestamped backup entries for database %s in %q.\n' "$database" "$backup_dir" >&2
        return 1
    fi

    local utc="${latest_time:0:4}-${latest_time:4:2}-${latest_time:6:2} ${latest_time:9:2}:${latest_time:11:2}:${latest_time:13:2}"
    local expected_snapshot="${latest_time:0:4}-${latest_time:4:2}-${latest_time:6:2}T${latest_time:9:2}:${latest_time:11:2}:${latest_time:13:2}Z"
    local created now age age_status=0
    if ! created=$(date -u -d "$utc" +%s); then
        printf 'FAIL: invalid UTC timestamp in %s.\n' "$latest" >&2
        return 1
    fi
    if ! now=$(date -u +%s); then
        echo 'UNKNOWN: could not read the current time.' >&2
        return 2
    fi
    age=$((now - created))
    printf 'Latest local backup: %s, age=%s seconds (limit %s hours, from filename UTC)\n' "$latest" "$age" "$max_age_hours"
    if (( age < 0 || age > max_age_hours * 3600 )); then
        echo 'FAIL: backup timestamp is in the future or exceeds the age limit.' >&2
        age_status=1
    fi

    local archive_path="$backup_dir/$latest" manifest="$backup_dir/$latest.sha256" checksum
    if [[ -L "$archive_path" || ! -f "$archive_path" || ! -s "$archive_path" ||
        -L "$manifest" || ! -f "$manifest" ]]; then
        echo 'FAIL: latest backup requires a nonempty regular archive and its regular .sha256 file, without symlinks.' >&2
        return 1
    fi
    if [[ ! -r "$archive_path" || ! -r "$manifest" ]] || ! checksum=$(sha256sum --binary < "$archive_path"); then
        echo 'UNKNOWN: cannot read the latest archive or checksum file.' >&2
        return 2
    fi
    # Build the exact manifest for this basename. Never treat a manifest as a list of paths to read.
    local compare_status=0
    printf '%s  %s\n' "${checksum%% *}" "$latest" | cmp -s -- "$manifest" - || compare_status=$?
    case "$compare_status" in
        0) echo 'Integrity: SHA-256 matches the local manifest.' ;;
        1) echo 'FAIL: SHA-256 mismatch or invalid manifest for the latest archive.' >&2; return 1 ;;
        *) echo 'UNKNOWN: could not compare the local manifest.' >&2; return 2 ;;
    esac

    local sidecar_status=0
    check_sidecar "$archive_path" "$database" "${checksum%% *}" "$expected_snapshot" || sidecar_status=$?
    if (( sidecar_status != 0 )); then
        return "$sidecar_status"
    fi
    return "$age_status"
}

echo 'Scope: local systemd and ciphertext/manifest checks only. A pass cannot prove a recent offsite copy or a successful restore.'
for cmd in systemctl date sha256sum cmp sed grep head stat awk; do
    if ! command -v "$cmd" >/dev/null 2>&1; then
        printf 'UNKNOWN: required command missing: %s.\n' "$cmd" >&2
        exit 2
    fi
done

status=0
for check in check_timer check_service; do
    check_status=0
    "$check" || check_status=$?
    if (( check_status > status )); then
        status=$check_status
    fi
done

for database in "${databases[@]}"; do
    check_status=0
    check_archive "$database" || check_status=$?
    case "$check_status" in
        0) verdict=PASS ;;
        1) verdict=FAIL ;;
        *) verdict=UNKNOWN ;;
    esac
    printf 'Database %s: %s\n' "$database" "$verdict"
    if (( check_status > status )); then
        status=$check_status
    fi
done

if (( status == 0 )); then
    echo 'PASS: local backup checks passed.'
fi
exit "$status"
