#!/usr/bin/env bash
# Check local encrypted PostgreSQL backups without loading deployment settings.
set -euo pipefail
export LC_ALL=C TZ=UTC

usage() {
    cat <<'EOF'
Usage: bash check-backup.sh --database NAME [--backup-dir PATH] [--max-age-hours HOURS]
Defaults: /var/backups/pencil2 and 25 hours (daily schedule with jitter).
Exit 0: local checks passed. 1: a check failed. 2: usage error or check unavailable.
EOF
}

database=''
backup_dir=/var/backups/pencil2
max_age_hours=25
while (( $# > 0 )); do
    case "$1" in
        -h|--help) usage; exit 0 ;;
        --database|--backup-dir|--max-age-hours)
            if (( $# < 2 )); then
                usage >&2
                exit 2
            fi
            case "$1" in
                --database) database="$2" ;;
                --backup-dir) backup_dir="$2" ;;
                --max-age-hours) max_age_hours="$2" ;;
            esac
            shift 2
            ;;
        *) usage >&2; exit 2 ;;
    esac
done
if [[ ! "$database" =~ ^[a-zA-Z0-9_.-]+$ || -z "$backup_dir" || ! "$max_age_hours" =~ ^[1-9][0-9]{0,5}$ ]]; then
    usage >&2
    exit 2
fi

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
    if [[ "${service[LoadState]}" != loaded ]]; then
        echo 'FAIL: pencil2-backup.service is not loaded.' >&2
        return 1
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

check_archive() {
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
    return "$age_status"
}

echo 'Scope: local systemd and ciphertext/manifest checks only. A pass cannot prove a recent offsite copy or a successful restore.'
for cmd in systemctl date sha256sum cmp; do
    if ! command -v "$cmd" >/dev/null 2>&1; then
        printf 'UNKNOWN: required command missing: %s.\n' "$cmd" >&2
        exit 2
    fi
done

status=0
for check in check_timer check_service check_archive; do
    check_status=0
    "$check" || check_status=$?
    if (( check_status > status )); then
        status=$check_status
    fi
done
if (( status == 0 )); then
    echo 'PASS: local backup checks passed.'
fi
exit "$status"
