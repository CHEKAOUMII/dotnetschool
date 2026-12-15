#!/usr/bin/env bash
# Run the real control flow with synthetic data and only local stand-ins.
set -euo pipefail
scripts="$(cd "$(dirname "$0")/.." && pwd)"
root="$(mktemp -d)"
trap 'rm -rf -- "$root"' EXIT
mkdir "$root/bin" "$root/evidence" "$root/mirror"
export PATH="$root/bin:$PATH" PENCIL2_DEPLOY_ENV_FILE="$root/unused"
export POSTGRES_DB=mock POSTGRES_USER=fixture POSTGRES_PASSWORD=synthetic AGE_RECIPIENT=synthetic
export BACKUP_DIR="$root/archives" PENCIL2_MONITORING_DIR="$root/evidence"
export STAGING_SYNTHETIC_ONLY=1 MOROCCO_SYNC_MODE=none
export SCHOOL_MIRROR_TARGET="test@invalid:$root/mirror"
printf '%s\n' '#!/bin/bash' 'echo dummy; exit "${dump_exit:-0}"' > "$root/bin/docker"
printf '%s\n' '#!/bin/bash' 'cat > "$4"' > "$root/bin/age"
printf '%s\n' '#!/bin/bash' 'exit 0' > "$root/bin/flock"
cat > "$root/bin/rsync" <<'MOCK'
#!/usr/bin/env bash
set -eu
shift 3
if [[ $1 == --chmod=* ]]; then
    cp "$2" "$3" "${4#*:}"
else
    cp "${1#*:}" "$2"
    if [[ "${corrupt:-}" == yes && "$1" == *.sha256 ]]; then
        echo mismatch >> "$2/$(basename "$1")"
    fi
fi
MOCK
chmod +x "$root/bin/"*
cd "$root/evidence"
if dump_exit=1 bash "$scripts/backup.sh"; then exit 1; fi
grep -q '"status":"failed"' local.json
grep -q '"status":"failed"' job.json
bash "$scripts/backup.sh"
grep -q '"status":"ok"' local.json
[[ ! -e external.json && ! -e last-external-success.json && ! -e restore.json ]]
[[ ! -e backup-policy.json && ! -e restore-drill.json ]]
export MOROCCO_SYNC_MODE=lan_mirror BACKUP_RETENTION_DAYS=17
bash "$scripts/backup.sh"
grep -q '"status":"ok"' external.json
grep -q '"status":"ok"' job.json
grep -q '"startedAtUtc":' job.json
cp last-external-success.json "$root/prior"
grep -q '"schema":"pencil2.recovery.v2"' recovery-v2.json
grep -q '"backupSizeBytes":[1-9]' recovery-v2.json
grep -q '"backupStartedAtUtc":' recovery-v2.json
cp recovery-v2.json "$root/prior-metrics"
cp backup-policy.json "$root/prior-policy"
if corrupt=yes BACKUP_RETENTION_DAYS=18 bash "$scripts/backup.sh"; then exit 1; fi
grep -q '"status":"ok"' local.json
grep -q '"status":"failed"' external.json
grep -q '"status":"failed"' job.json
cmp last-external-success.json "$root/prior"
cmp recovery-v2.json "$root/prior-metrics"
cmp backup-policy.json "$root/prior-policy"
[[ ! -e restore.json && ! -e restore-drill.json ]]
MONITORED_STORAGE_PATH="$root" bash "$scripts/monitor-disk.sh"
grep -q '"storageUsedPercent":[0-9]' disk.json
if grep -Eq 'mock|synthetic|invalid|archive|mirror' ./*.json; then exit 1; fi
# Check the actual producer/consumer boundary without configuring a webhook or network probe.
"${PYTHON:-python3}" -B - "$scripts/../monitoring" <<'PY'
import json
import sys
from pathlib import Path

monitor = Path(sys.argv[1])
sys.path.insert(0, str(monitor))
from pencil2_monitor.config import load_config
from pencil2_monitor.evaluate import evaluate
from pencil2_monitor.evidence import load_evidence
from pencil2_monitor.probe import EndpointProbe
from pencil2_monitor.timeutil import current_utc

now = current_utc()
settings = load_config(monitor / "config.example.json")
evidence = load_evidence(Path.cwd(), now)
verified = json.loads(Path("last-external-success.json").read_text())["measuredAtUtc"]
assert json.loads(Path("backup-policy.json").read_text()) == {
    "schema": 1, "measuredAtUtc": verified, "retentionDays": 17,
    "encryption": "age", "checksum": "sha256"
}
assert evidence.disk.percent is not None
probes = (EndpointProbe("healthz", None), EndpointProbe("readyz", None))
assessment = evaluate(now, probes, evidence, settings)
failures = {item.incident for item in assessment.findings if item.severity == "failure"}
assert failures == {"backup-job", "backup-external"}, failures
assert assessment.last_good_external_at is not None
PY
echo "Monitoring evidence checks passed."
