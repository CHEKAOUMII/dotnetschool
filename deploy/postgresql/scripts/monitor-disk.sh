#!/usr/bin/env bash
# Schedule independently of backup.sh. Export neither the path nor the device.
set -euo pipefail
umask 077
: "${PENCIL2_MONITORING_DIR:?Set the private evidence directory}"
: "${MONITORED_STORAGE_PATH:?Set the mounted filesystem to measure}"
percent="$(LC_ALL=C df -P -- "$MONITORED_STORAGE_PATH" | awk 'NR==2 {sub(/%$/, "", $5); print $5}')"
[[ "$percent" =~ ^[0-9]{1,3}$ && "$percent" -le 100 ]] || exit 1
temp="$(mktemp "$PENCIL2_MONITORING_DIR/.disk.XXXXXXXX")"
trap 'rm -f -- "$temp"' EXIT
printf '{"storageUsedPercent":%s,"measuredAtUtc":"%s"}\n' "$percent" "$(date -u +%FT%TZ)" > "$temp"
chmod 640 "$temp"
mv -fT "$temp" "$PENCIL2_MONITORING_DIR/disk.json"
