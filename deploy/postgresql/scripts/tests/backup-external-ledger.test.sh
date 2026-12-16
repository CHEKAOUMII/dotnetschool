#!/usr/bin/env bash
# Offline fixture tests for backup.sh external signed revocation ledger &
# separated archive_generation / access_generation discovery (A2, V19/V31).
# Uses real openssl for detached SHA-256 signatures and fake docker/age/flock on PATH.
set -euo pipefail
export LC_ALL=C TZ=UTC

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
fixture="$(mktemp -d)"
cleanup() {
    rm -rf -- "$fixture"
}
trap cleanup EXIT

mkdir -p "$fixture/bin" "$fixture/backups" "$fixture/storage"
export PATH="$fixture/bin:$PATH"

cat > "$fixture/bin/flock" <<'EOF'
#!/usr/bin/env bash
exit 0
EOF
chmod +x "$fixture/bin/flock"

cat > "$fixture/bin/age" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
out=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        -r) shift 2 ;;
        -o) out="$2"; shift 2 ;;
        *) shift ;;
    esac
done
cat > "$out"
EOF
chmod +x "$fixture/bin/age"

cat > "$fixture/bin/docker" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
args="$*"
if [[ "$args" == *"pg_dump"* ]]; then
    printf 'PGDMP-SYNTHETIC'
    exit 0
fi
if [[ "$args" == *"to_regclass('director.archives')"* ]]; then
    printf '1\n'
    exit 0
fi
if [[ "$args" == *"FROM registry.tenants"* ]]; then
    cat "$TEST_REGISTRY_ROWS"
    exit 0
fi
if [[ "$args" == *"information_schema.tables"* ]]; then
    printf 'registry-tables-md5:0123456789abcdef0123456789abcdef\n'
    exit 0
fi
if [[ "$args" == *"__EFMigrationsHistory"* ]]; then
    printf '20261215100000_0011_DirectorLicenseSessionBinding\n'
    exit 0
fi
exit 1
EOF
chmod +x "$fixture/bin/docker"

openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$fixture/priv.pem" 2>/dev/null
openssl pkey -in "$fixture/priv.pem" -pubout -out "$fixture/pub.pem" 2>/dev/null

TENANT_PURGED="11111111-1111-4111-8111-111111111111"
TENANT_ACTIVE_NEWGEN="22222222-2222-4222-8222-222222222222"
TENANT_DIFF_ARCHIVE_GEN="33333333-3333-4333-8333-333333333333"
TENANT_DIFF_ACCESS_GEN="44444444-4444-4444-8444-444444444444"
TENANT_PURGE_DECISION_ONLY="55555555-5555-4555-8555-555555555555"

GENESIS="0000000000000000000000000000000000000000000000000000000000000000"
FP1="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
FP2="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
FP3="cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"

write_valid_ledger() {
    cat > "$fixture/ledger.jsonl" <<EOF
{"seq":1,"eventId":"00000000-0000-4000-8000-000000000001","kind":"OperationallyDeleted","tenantId":"${TENANT_PURGED}","generation":1,"archiveGeneration":1,"accessGeneration":3,"archiveId":"aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa","occurredAtUtc":"2027-04-02T10:00:00Z","previousFingerprint":"${GENESIS}","fingerprint":"${FP1}","authenticationTag":""}
{"seq":2,"eventId":"00000000-0000-4000-8000-000000000002","kind":"OperationallyDeleted","tenantId":"${TENANT_ACTIVE_NEWGEN}","generation":1,"archiveGeneration":1,"accessGeneration":3,"archiveId":"bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb","occurredAtUtc":"2027-04-02T10:00:00Z","previousFingerprint":"${FP1}","fingerprint":"${FP2}","authenticationTag":""}
{"seq":3,"eventId":"00000000-0000-4000-8000-000000000003","kind":"PurgeDecision","tenantId":"${TENANT_PURGE_DECISION_ONLY}","generation":1,"archiveGeneration":1,"accessGeneration":3,"archiveId":"cccccccc-cccc-4ccc-8ccc-cccccccccccc","occurredAtUtc":"2027-04-02T10:00:00Z","previousFingerprint":"${FP2}","fingerprint":"${FP3}","authenticationTag":""}
EOF
    openssl dgst -sha256 -sign "$fixture/priv.pem" -out "$fixture/ledger.jsonl.sig" "$fixture/ledger.jsonl"
}

cat > "$fixture/registry_rows.txt" <<EOF
${TENANT_PURGED}|db_purged|Archived|3|1|OperationallyDeleted
${TENANT_ACTIVE_NEWGEN}|db_active_newgen|Active|4|1|OperationallyDeleted
${TENANT_DIFF_ARCHIVE_GEN}|db_diff_arch|Archived|3|2|Sealed
${TENANT_DIFF_ACCESS_GEN}|db_diff_access|Archived|4|1|OperationallyDeleted
${TENANT_PURGE_DECISION_ONLY}|db_decision_only|Archived|3|1|PurgePending
EOF

run_backup() {
    rm -rf "${fixture}/backups"/*
    TEST_REGISTRY_ROWS="$fixture/registry_rows.txt" \
    PENCIL2_DEPLOY_ENV_FILE="$fixture/nonexistent.env" \
    BACKUP_DIR="$fixture/backups" \
    AGE_RECIPIENT="age1syntheticrecipient0000000000000000000000000000000000000000" \
    MOROCCO_SYNC_MODE="none" \
    STAGING_SYNTHETIC_ONLY="1" \
    POSTGRES_DB="registry" \
    POSTGRES_USER="synthetic" \
    POSTGRES_PASSWORD="synthetic-password" \
    PENCIL2_REGISTRY_DATABASE="registry" \
    PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE="$fixture/ledger.jsonl" \
    PENCIL2_LEDGER_PUBLIC_KEY_FILE="$fixture/pub.pem" \
    bash "$script_dir/backup.sh"
}

write_valid_ledger
output="$(run_backup 2>&1)"
if [[ "$output" != *"Skipping school target for tenant ${TENANT_PURGED}: proven-purged archive generation 1 at access generation 3"* ]]; then
    echo "FAIL: expected TENANT_PURGED to be excluded" >&2
    echo "$output" >&2
    exit 1
fi
if ls "$fixture/backups"/pencil2_db_purged_*.dump.age >/dev/null 2>&1; then
    echo "FAIL: db_purged should not have been dumped" >&2
    exit 1
fi
for db in registry db_active_newgen db_diff_arch db_diff_access db_decision_only; do
    if ! ls "$fixture/backups"/pencil2_${db}_*.dump.age >/dev/null 2>&1; then
        echo "FAIL: expected live/non-excluded database '$db' to be backed up" >&2
        exit 1
    fi
done
echo "PASS valid signed ledger skips only proven-purged generation and backs up all live/other-generation targets"

# Tampered ledger must fail OpenSSL signature verification
printf ' \n' >> "$fixture/ledger.jsonl"
if run_backup >/dev/null 2>&1; then
    echo "FAIL: tampered ledger should have been rejected" >&2
    exit 1
fi
echo "PASS tampered ledger rejected by openssl signature verification"

# Missing .sig must fail
write_valid_ledger
rm -f "$fixture/ledger.jsonl.sig"
if run_backup >/dev/null 2>&1; then
    echo "FAIL: missing .sig should have been rejected" >&2
    exit 1
fi
echo "PASS missing detached signature rejected"

# Broken previousFingerprint chain even if re-signed must fail validate_external_ledger
cat > "$fixture/ledger.jsonl" <<EOF
{"seq":1,"eventId":"00000000-0000-4000-8000-000000000001","kind":"OperationallyDeleted","tenantId":"${TENANT_PURGED}","generation":1,"archiveGeneration":1,"accessGeneration":3,"archiveId":"aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa","occurredAtUtc":"2027-04-02T10:00:00Z","previousFingerprint":"${FP1}","fingerprint":"${FP1}","authenticationTag":""}
EOF
openssl dgst -sha256 -sign "$fixture/priv.pem" -out "$fixture/ledger.jsonl.sig" "$fixture/ledger.jsonl"
if run_backup >/dev/null 2>&1; then
    echo "FAIL: broken previousFingerprint chain should have been rejected" >&2
    exit 1
fi
echo "PASS broken previousFingerprint chain rejected"
