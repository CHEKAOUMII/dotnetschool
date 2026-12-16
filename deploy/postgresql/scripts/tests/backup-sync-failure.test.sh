#!/usr/bin/env bash
# Run the production sync and retention stages at script scope, with no external I/O.
set -euo pipefail
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
fixture="$(mktemp -d)"
trap 'rm -rf -- "$fixture"' EXIT
sed -n '/^stage=external$/,$p' "$script_dir/backup.sh" > "$fixture/stages.sh"
export fixture
if bash -eu -o pipefail <<'EOF' > "$fixture/output" 2>&1
MOROCCO_SYNC_MODE=oci
TARGET_DATABASES=(first second)
TARGET_KINDS=(registry school)
RESULT_OK=(1 1)
RESULT_ERROR=("" "")
RESULT_SIZE=(10 20)
TOTAL_VERIFIED_BYTES=0
local_failures=0
external_failures=0
retention_failures=0
sync_one_offsite() { echo "sync $1"; [[ "$1" == 1 ]]; }
record_target_result() { RESULT_OK[$1]="$2"; RESULT_ERROR[$1]="$3"; }
record_evidence() { echo "evidence $*"; }
publish_backup_targets() { echo "targets ${RESULT_ERROR[0]} ${RESULT_OK[1]}"; }
prune_one_target() { echo "prune $1"; }
source "$fixture/stages.sh"
EOF
then
    echo "Expected aggregate failure after a failed sync" >&2
    exit 1
fi
cat "$fixture/output"
grep -qx 'sync 1' "$fixture/output"
grep -qx 'evidence external failed' "$fixture/output"
grep -qx 'targets sync-failed 1' "$fixture/output"
grep -qx 'prune second' "$fixture/output"
if grep -qx 'prune first' "$fixture/output"; then exit 1; fi
grep -q 'local=0 external=1 retention=0' "$fixture/output"
