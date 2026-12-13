#!/usr/bin/env bash
# Offline fixture tests. Put a fake systemctl first on PATH before running any checks.
set -euo pipefail
export LC_ALL=C TZ=UTC

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
fixture="$(mktemp -d)"
archives="$fixture/archives"
mkdir "$archives"
cleanup() {
    rm -f -- "$fixture/systemctl" "$fixture/timer" "$fixture/service" "$archives"/*.dump.age "$archives"/*.dump.age.sha256
    rmdir -- "$archives" "$fixture"
}
trap cleanup EXIT

export PATH="$fixture:$PATH"
export BACKUP_CHECK_FIXTURE="$fixture"
cat > "$fixture/systemctl" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
[[ $# == 7 && $1 == --system && $2 == --no-pager && $3 == show && $4 == --all && $5 == --property=* && $6 == -- ]]
case "$7" in
    pencil2-backup.timer) cat "$BACKUP_CHECK_FIXTURE/timer" ;;
    pencil2-backup.service) cat "$BACKUP_CHECK_FIXTURE/service" ;;
    *) exit 98 ;;
esac
EOF
chmod +x "$fixture/systemctl"
[[ $(command -v systemctl) == "$fixture/systemctl" ]]

timer_fixture() {
    cat > "$fixture/timer" <<EOF
LoadState=${3:-loaded}
ActiveState=$2
UnitFileState=$1
NextElapseUSecRealtime=Sun 2026-12-13 02:20:00 UTC
EOF
}

service_fixture() {
    cat > "$fixture/service" <<EOF
ExecMainStatus=$3
LoadState=loaded
Result=$1
ExecMainExitTimestamp=$4
ActiveState=${5:-inactive}
ExecMainCode=$2
EOF
}

write_pair() (
    cd "$archives"
    printf 'synthetic ciphertext fixture\n' > "$1"
    # Match GNU/Linux backup.sh's default two-space manifest separator.
    sha256sum --text "$1" > "$1.sha256"
)

assert_check() {
    local name="$1" expected_status="$2" expected_text="$3" output status=0
    shift 3
    output=$(bash "$script_dir/check-backup.sh" --backup-dir "$archives" "$@" 2>&1) || status=$?
    if [[ "$status" != "$expected_status" || "$output" != *"$expected_text"* ||
        ( "$status" != 0 && "$output" == *'PASS: local backup checks passed.'* ) ]]; then
        printf 'FAIL %s (expected exit %s and %q, got %s)\n%s\n' "$name" "$expected_status" "$expected_text" "$status" "$output" >&2
        exit 1
    fi
    printf 'PASS %s\n' "$name"
}

timer_fixture enabled active
service_fixture success 1 0 'Sat 2026-12-12 02:20:00 UTC'
older="pencil2_pencil2_$(date -u -d '3 hours ago' +%Y%m%dT%H%M%SZ).dump.age"
recent="pencil2_pencil2_$(date -u -d '2 hours ago' +%Y%m%dT%H%M%S.123456789Z).dump.age"
newer="pencil2_pencil2_$(date -u -d '30 minutes ago' +%Y%m%dT%H%M%SZ).dump.age"
future="pencil2_pencil2_$(date -u -d 'tomorrow' +%Y%m%dT%H%M%S.123456789Z).dump.age"
write_pair "$older"
write_pair "$recent"
assert_check 'healthy local inventory' 0 'A pass cannot prove a recent offsite copy or a successful restore.' --database pencil2
assert_check 'newest timestamp selected' 0 "$recent, age=" --database pencil2
assert_check 'fresh file with old filename is stale' 1 'exceeds the age limit' --database pencil2 --max-age-hours 1
assert_check 'wrong database filtered out' 1 'no timestamped backup entries' --database other
assert_check 'database required' 2 'Usage:'
assert_check 'unknown directory' 2 'cannot read or search backup directory' --database pencil2 --backup-dir "$fixture/absent"

write_pair "$newer"
assert_check 'legacy timestamp ordered with fractional timestamp' 0 "$newer, age=" --database pencil2
rm -- "$archives/$newer"
assert_check 'newer manifest without archive' 1 'latest backup requires' --database pencil2
write_pair "$newer"
rm -- "$archives/$newer.sha256"
assert_check 'newer archive without manifest' 1 'latest backup requires' --database pencil2
write_pair "$newer"
printf 'tampered\n' >> "$archives/$newer"
assert_check 'tampered ciphertext' 1 'SHA-256 mismatch' --database pencil2
write_pair "$newer"
cp -- "$archives/$recent.sha256" "$archives/$newer.sha256"
assert_check 'same digest for a different archive name' 1 'invalid manifest' --database pencil2
write_pair "$newer"
printf 'extra line\n' >> "$archives/$newer.sha256"
assert_check 'extra manifest record' 1 'invalid manifest' --database pencil2
write_pair "$newer"
: > "$archives/$newer"
assert_check 'empty archive' 1 'nonempty regular archive' --database pencil2
rm -- "$archives/$newer" "$archives/$newer.sha256"

write_pair "$future"
assert_check 'future-dated backup' 1 'in the future' --database pencil2
rm -- "$archives/$future" "$archives/$future.sha256"

timer_fixture disabled active
assert_check 'disabled timer' 1 'enabled state=disabled' --database pencil2
timer_fixture enabled inactive
assert_check 'inactive timer' 1 'active state=inactive' --database pencil2
timer_fixture '' inactive not-found
assert_check 'missing timer' 1 'timer is not loaded' --database pencil2
timer_fixture enabled active
service_fixture exit-code 1 1 'Sat 2026-12-12 02:20:00 UTC'
assert_check 'failed backup service' 1 'result=exit-code' --database pencil2
service_fixture success 0 0 ''
assert_check 'default success before first run is unknown' 2 'no confirmed successful completion' --database pencil2
service_fixture success 1 0 'Sat 2026-12-12 02:20:00 UTC' activating
assert_check 'backup in progress is unknown' 2 'no confirmed successful completion' --database pencil2
rm -- "$fixture/service"
assert_check 'systemctl query fails' 2 'could not read pencil2-backup.service' --database pencil2
