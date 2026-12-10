#!/usr/bin/env bash
# Synthetic staging verification for the Pencil2 PostgreSQL slice (ADR-0003).
# Brings up PostgreSQL 19 without publishing 5432, applies the EF baseline,
# runs two Pencil2.Migrator dry-runs against a synthetic fixture, and checks
# that both reconcile at 100% with no committed domain rows.
#
# Usage (from any directory, on Ubuntu or Git Bash):
#   bash deploy/postgresql/scripts/verify-staging.sh
#   bash deploy/postgresql/scripts/verify-staging.sh --fresh
#   bash deploy/postgresql/scripts/verify-staging.sh --https
#
# Options:
#   --fresh         Recreate the staging volume before the drill
#   --skip-api      Do not publish or probe Pencil2.Server
#   --skip-backup   Do not run backup.sh / verify-restore.sh
#   --https         After the API probe, run scripts/verify-https.sh
#
# The drill refuses to start unless STAGING_SYNTHETIC_ONLY=1 and never syncs
# backups off the machine (MOROCCO_SYNC_MODE is forced to none).
# This drill requires PostgreSQL 19.

set -euo pipefail
umask 077

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
REPO_ROOT="$(cd "${DEPLOY_DIR}/../.." && pwd)"
ENV_STAGING="${DEPLOY_DIR}/.env.staging"
WORK="${DEPLOY_DIR}/.staging-work"
RUNTIME_IMAGE="mcr.microsoft.com/dotnet/runtime:10.0@sha256:b724880e30980ccced5d2ec2d25bd878ea68bc03dd5fa366ba87ec918d424583"

FRESH=0
SKIP_API=0
SKIP_BACKUP=0
RUN_HTTPS=0
for arg in "$@"; do
    case "${arg}" in
        --fresh) FRESH=1 ;;
        --skip-api) SKIP_API=1 ;;
        --skip-backup) SKIP_BACKUP=1 ;;
        --https) RUN_HTTPS=1 ;;
        -h|--help)
            sed -n '2,20p' "$0"
            exit 0
            ;;
        *)
            echo "Unknown argument: ${arg}" >&2
            exit 2
            ;;
    esac
done

if [[ "${RUN_HTTPS}" == "1" && "${SKIP_API}" == "1" ]]; then
    echo "ERROR: --https needs the API container. Do not combine it with --skip-api." >&2
    exit 2
fi

say() {
    echo "[$(date -u +%FT%TZ)] $*"
}

require_cmd() {
    if ! command -v "$1" >/dev/null 2>&1; then
        echo "ERROR: required command not found: $1" >&2
        exit 1
    fi
}

compose_sep() {
    case "$(uname -s)" in
        MINGW*|MSYS*|CYGWIN*) printf ';' ;;
        *) printf ':' ;;
    esac
}

docker_path() {
    if command -v cygpath >/dev/null 2>&1; then
        cygpath -w "$1"
    else
        printf '%s' "$1"
    fi
}

require_cmd docker
require_cmd dotnet
if [[ "${SKIP_BACKUP}" != "1" ]]; then
    require_cmd age
    require_cmd age-keygen
    require_cmd sha256sum
fi

case "$(docker info --format '{{.Architecture}}')" in
    aarch64|arm64) PUBLISH_RID=linux-arm64 ;;
    x86_64|amd64) PUBLISH_RID=linux-x64 ;;
    *) echo "ERROR: unsupported Docker engine architecture." >&2; exit 1 ;;
esac

if [[ ! -f "${ENV_STAGING}" ]]; then
    cp "${DEPLOY_DIR}/.env.staging.example" "${ENV_STAGING}"
    chmod 600 "${ENV_STAGING}" || true
    say "Wrote ${ENV_STAGING} from .env.staging.example (synthetic placeholders)."
fi

set -a
# shellcheck disable=SC1090
source "${ENV_STAGING}"
set +a

if [[ "${STAGING_SYNTHETIC_ONLY:-}" != "1" ]]; then
    echo "ERROR: refusing to run. Set STAGING_SYNTHETIC_ONLY=1 in .env.staging. Staging is synthetic data only." >&2
    exit 1
fi

if [[ "${MOROCCO_SYNC_MODE:-none}" != "none" ]]; then
    echo "ERROR: refusing to run. MOROCCO_SYNC_MODE must be none for this local drill." >&2
    exit 1
fi

: "${POSTGRES_DB:?POSTGRES_DB must be set}"
: "${POSTGRES_USER:?POSTGRES_USER must be set}"
: "${POSTGRES_PASSWORD:?POSTGRES_PASSWORD must be set}"
: "${POSTGRES_APP_USER:?POSTGRES_APP_USER must be set}"
: "${POSTGRES_APP_PASSWORD:?POSTGRES_APP_PASSWORD must be set}"

export COMPOSE_PROJECT_NAME=pencil2staging
export COMPOSE_FILE="docker-compose.yml$(compose_sep)docker-compose.staging.yml"
export PENCIL2_DEPLOY_ENV_FILE="${ENV_STAGING}"
export MOROCCO_SYNC_MODE=none
export PENCIL2_SERVER_IMAGE="${PENCIL2_SERVER_IMAGE:-pencil2-server:staging}"
export RESTORE_ROW_MINIMUMS="${RESTORE_ROW_MINIMUMS:-server_sessions:0,school_years:0,users:0,students:0,teachers:0}"
printf -v PENCIL2_TARGET_POSTGRES_CS 'Host=127.0.0.1;Port=5432;Database="%s";Username="%s";Password="%s";Pooling=false' \
    "${POSTGRES_DB//\"/\"\"}" "${POSTGRES_USER//\"/\"\"}" "${POSTGRES_PASSWORD//\"/\"\"}"
export PENCIL2_TARGET_POSTGRES_CS

cd "${DEPLOY_DIR}"
mkdir -p "${WORK}/reports" "${WORK}/publish" "${WORK}/backups"
WORK_MOUNT="$(docker_path "${WORK}")"

compose() {
    docker compose --env-file "${ENV_STAGING}" "$@"
}

postgres_admin() {
    PGPASSWORD="${POSTGRES_PASSWORD}" compose exec -e PGPASSWORD -T postgres \
        psql -X -w -U "${POSTGRES_USER}" -d "${POSTGRES_DB}" -v ON_ERROR_STOP=1 "$@"
}

if [[ "${FRESH}" == "1" ]]; then
    say "Recreating the synthetic staging volume."
    compose --profile '*' down -v --remove-orphans
fi

say "Starting PostgreSQL 19 (port 5432 stays unpublished)."
compose up -d postgres

postgres_status=""
for _ in $(seq 1 30); do
    postgres_status="$(docker inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' pencil2-staging-postgres 2>/dev/null || true)"
    if [[ "${postgres_status}" == "healthy" ]]; then
        break
    fi
    sleep 2
done

if [[ "${postgres_status}" != "healthy" ]]; then
    echo "ERROR: pencil2-staging-postgres did not become healthy (status=${postgres_status})." >&2
    docker logs pencil2-staging-postgres >&2 || true
    exit 1
fi

# Image EXPOSE shows up as "5432/tcp": null. Only HostConfig.PortBindings means
# the port was published onto the host.
published_ports="$(docker inspect -f '{{json .HostConfig.PortBindings}}' pencil2-staging-postgres)"
if [[ "${published_ports}" != "{}" && "${published_ports}" != "null" ]]; then
    echo "ERROR: staging postgres published host ports: ${published_ports}" >&2
    exit 1
fi

internal_flag="$(docker network inspect pencil2_staging_internal --format '{{.Internal}}')"
if [[ "${internal_flag}" != "true" ]]; then
    echo "ERROR: pencil2_staging_internal is not an internal network (Internal=${internal_flag})." >&2
    exit 1
fi

server_version="$(postgres_admin -tAc "SHOW server_version;")"
server_version="$(printf '%s' "${server_version}" | tr -d '[:space:]')"
collation="$(postgres_admin -tAc "SELECT datcollate || '/' || datctype FROM pg_database WHERE datname = current_database();")"
collation="$(printf '%s' "${collation}" | tr -d '[:space:]')"
say "PostgreSQL ${server_version}; collation ${collation}; published ports ${published_ports}."

if [[ "${server_version}" != 19.* ]]; then
    echo "ERROR: expected PostgreSQL 19, got '${server_version}'." >&2
    exit 1
fi
if [[ "${collation}" != "C/C" ]]; then
    echo "ERROR: expected LC_COLLATE/LC_CTYPE C/C, got '${collation}'." >&2
    exit 1
fi

app_restricted="$(postgres_admin -tA -v app_user="${POSTGRES_APP_USER}" <<'EOSQL'
SELECT (NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolbypassrls)
    AND NOT has_schema_privilege(rolname, 'public', 'CREATE'))::text
FROM pg_roles WHERE rolname = :'app_user';
EOSQL
)"
app_restricted="$(printf '%s' "${app_restricted}" | tr -d '[:space:]')"
if [[ "${app_restricted}" != "true" ]]; then
    echo "ERROR: ${POSTGRES_APP_USER} is missing or has privileges beyond the runtime role." >&2
    exit 1
fi

public_hardened="$(
    postgres_admin -tA -v app_user="${POSTGRES_APP_USER}" \
        -v connection_limit="${POSTGRES_APP_CONNECTION_LIMIT:-40}" <<'EOSQL'
SELECT (
    NOT EXISTS (
        SELECT 1
        FROM pg_database d
        CROSS JOIN LATERAL aclexplode(COALESCE(d.datacl, acldefault('d', d.datdba))) acl
        WHERE d.datname = current_database() AND acl.grantee = 0
    )
    AND NOT EXISTS (
        SELECT 1
        FROM pg_namespace n
        CROSS JOIN LATERAL aclexplode(COALESCE(n.nspacl, acldefault('n', n.nspowner))) acl
        WHERE n.nspname = 'public' AND acl.grantee = 0
    )
    AND (SELECT rolconnlimit = :'connection_limit'::integer FROM pg_roles WHERE rolname = :'app_user')
    AND string_to_array(current_setting('log_connections'), ',') @> ARRAY['receipt','authentication','authorization']
    AND current_setting('log_disconnections') = 'on'
    AND NOT EXISTS (SELECT 1 FROM pg_hba_file_rules WHERE auth_method = 'trust' OR error IS NOT NULL)
)::text;
EOSQL
)"
public_hardened="$(printf '%s' "${public_hardened}" | tr -d '[:space:]')"
if [[ "${public_hardened}" != "true" ]]; then
    echo "ERROR: Staging database privileges, limits, logging, or authentication did not pass verification." >&2
    exit 1
fi

say "Publishing the staging helper and Pencil2.Migrator for ${PUBLISH_RID}."
dotnet publish "${REPO_ROOT}/dotnet/tools/Pencil2.StagingVerify/Pencil2.StagingVerify.csproj" \
    -c Release -r "${PUBLISH_RID}" --self-contained false \
    -p:DebugType=None -p:DebugSymbols=false \
    -o "${WORK}/publish/staging"
dotnet publish "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/Pencil2.Migrator.csproj" \
    -c Release -r "${PUBLISH_RID}" --self-contained false \
    -p:DebugType=None -p:DebugSymbols=false \
    -o "${WORK}/publish/migrator"

run_on_postgres_net() {
    docker run --rm \
        --network "container:pencil2-staging-postgres" \
        --user "$(id -u):$(id -g)" \
        -v "${WORK_MOUNT}:/work" \
        -e PENCIL2_TARGET_POSTGRES_CS \
        --entrypoint dotnet "${RUNTIME_IMAGE}" "$@"
}

say "Applying the PostgreSQL baseline migration inside the database network namespace."
run_on_postgres_net /work/publish/staging/Pencil2.StagingVerify.dll apply-schema

app_school_years="$(compose exec -T postgres sh -ec '
    PGPASSWORD="$POSTGRES_APP_PASSWORD" psql -h 127.0.0.1 -U "$POSTGRES_APP_USER" \
        -d "$POSTGRES_DB" -tAc "SELECT count(*) FROM public.school_years;"
')"
app_school_years="$(printf '%s' "${app_school_years}" | tr -d '[:space:]')"
if [[ "${app_school_years}" != "0" ]]; then
    echo "ERROR: ${POSTGRES_APP_USER} could not read an empty school_years table (got '${app_school_years}')." >&2
    exit 1
fi

domain_rows() {
    local total=0
    local tables table count
    tables="$(postgres_admin -tAc "SELECT tablename FROM pg_tables WHERE schemaname = 'public' AND tablename <> '__EFMigrationsHistory' AND tablename !~ '^server_' ORDER BY 1;")"
    while IFS= read -r table; do
        table="${table//$'\r'/}"
        table="${table#"${table%%[![:space:]]*}"}"
        table="${table%"${table##*[![:space:]]}"}"
        if [[ -z "${table}" ]]; then
            continue
        fi
        if [[ ! "${table}" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]]; then
            echo "ERROR: refusing to count unexpected table name '${table}'." >&2
            exit 1
        fi
        count="$(postgres_admin -tAc "SELECT count(*) FROM public.\"${table}\";")"
        count="${count//$'\r'/}"
        count="${count//[[:space:]]/}"
        total=$((total + count))
    done <<< "${tables}"
    printf '%s' "${total}"
}

rows_now="$(domain_rows)"
rows_now="$(printf '%s' "${rows_now}" | tr -d '[:space:]')"
if [[ "${rows_now}" != "0" ]]; then
    echo "ERROR: staging database already has ${rows_now} committed domain rows. Re-run with --fresh." >&2
    exit 1
fi

say "Creating the synthetic plaintext SQLite fixture (one collegial cycle, no personal data)."
run_on_postgres_net /work/publish/staging/Pencil2.StagingVerify.dll create-fixture --sqlite /work/synthetic.db

assert_dry_run() {
    local summary="$1"
    local label="$2"
    if ! grep -q '"succeeded": true' "${summary}"; then
        echo "ERROR: ${label} did not succeed. See ${summary}." >&2
        exit 1
    fi
    if ! grep -q '"wasDryRun": true' "${summary}"; then
        echo "ERROR: ${label} was not a dry-run." >&2
        exit 1
    fi
    if ! grep -q '"reconciliation100PercentMatch": true' "${summary}"; then
        echo "ERROR: ${label} was not a 100% reconciliation." >&2
        exit 1
    fi
    if ! grep -q '"sequencesSynchronized": 0' "${summary}"; then
        echo "ERROR: ${label} synchronized sequences; a dry-run must not." >&2
        exit 1
    fi
    if ! grep -q '"errorCount": 0' "${summary}"; then
        echo "ERROR: ${label} reported errors." >&2
        exit 1
    fi
    local copied
    copied="$(sed -n 's/.*"totalRowsCopied": \([0-9][0-9]*\).*/\1/p' "${summary}" | head -n 1)"
    if [[ -z "${copied}" || "${copied}" -lt 1 ]]; then
        echo "ERROR: ${label} copied no rows." >&2
        exit 1
    fi
    local committed
    committed="$(domain_rows)"
    committed="$(printf '%s' "${committed}" | tr -d '[:space:]')"
    if [[ "${committed}" != "0" ]]; then
        echo "ERROR: ${label} left ${committed} committed domain rows." >&2
        exit 1
    fi
    say "${label}: 100% reconciliation, rowsCopied=${copied}, committedDomainRows=0."
}

say "Dry-run 1 of 2."
run_on_postgres_net /work/publish/migrator/Pencil2.Migrator.dll \
    dry-run --sqlite /work/synthetic.db --report-out /work/reports/dry-run-1.json \
    | tee "${WORK}/reports/dry-run-1.summary.json"
assert_dry_run "${WORK}/reports/dry-run-1.summary.json" "dry-run 1"

say "Dry-run 2 of 2."
run_on_postgres_net /work/publish/migrator/Pencil2.Migrator.dll \
    dry-run --sqlite /work/synthetic.db --report-out /work/reports/dry-run-2.json \
    | tee "${WORK}/reports/dry-run-2.summary.json"
assert_dry_run "${WORK}/reports/dry-run-2.summary.json" "dry-run 2"

if ! cmp -s "${WORK}/reports/dry-run-1.summary.json" "${WORK}/reports/dry-run-2.summary.json"; then
    echo "ERROR: the two dry-run summaries differ." >&2
    exit 1
fi
say "The two dry-run summaries match."

BACKUP_STATUS="not-run"
if [[ "${SKIP_BACKUP}" == "1" ]]; then
    BACKUP_STATUS="skipped"
    say "Backup restore drill skipped (--skip-backup)."
else
    mkdir -p "${WORK}/age"
    chmod 700 "${WORK}/age" || true
    if [[ ! -f "${WORK}/age/age.key" ]]; then
        age-keygen -o "${WORK}/age/age.key"
    fi
    AGE_RECIPIENT="$(age-keygen -y "${WORK}/age/age.key")"
    if [[ "${AGE_RECIPIENT}" != age1* ]]; then
        echo "ERROR: age-keygen did not produce an age1 recipient." >&2
        exit 1
    fi
    export AGE_RECIPIENT
    export AGE_IDENTITY_FILE="${WORK}/age/age.key"
    export BACKUP_DIR="${WORK}/backups"
    MIN_TABLES="$(postgres_admin -tAc "SELECT count(*) FROM pg_tables WHERE schemaname = 'public';")"
    MIN_TABLES="$(printf '%s' "${MIN_TABLES}" | tr -d '[:space:]')"
    export MIN_TABLES
    say "Running encrypted backup and disposable restore verification (public recipient ${AGE_RECIPIENT})."
    bash ./scripts/backup.sh
    bash ./scripts/verify-restore.sh
    BACKUP_STATUS="pass"
fi

API_STATUS="not-run"
if [[ "${SKIP_API}" == "1" ]]; then
    API_STATUS="skipped"
    say "API health skipped (--skip-api)."
else
    say "Publishing Pencil2.Server and starting it on 127.0.0.1:18080."
    dotnet publish "${REPO_ROOT}/dotnet/src/Pencil2.Server/Pencil2.Server.csproj" \
        -c Release -r "${PUBLISH_RID}" --self-contained false \
        -p:DebugType=None -p:DebugSymbols=false \
        -o "${WORK}/publish/server"
    docker build \
        -f "$(docker_path "${DEPLOY_DIR}/Dockerfile.server-runtime")" \
        -t "${PENCIL2_SERVER_IMAGE}" \
        "$(docker_path "${WORK}/publish/server")"
    docker run --rm --entrypoint /bin/bash "${PENCIL2_SERVER_IMAGE}" -ec \
        'test ! -e /app/Dockerfile && test ! -e /app/appsettings.Development.json && ! find /app -type f \( -name "*.pdb" -o -name "*.xml" -o -name "*.map" \) -print -quit | grep -q .'
    compose up -d pencil2-server

    fetch_url() {
        local url="$1"
        if command -v curl >/dev/null 2>&1; then
            curl -fsS --max-time 5 "${url}"
            return
        fi
        if command -v wget >/dev/null 2>&1; then
            wget -qO- --timeout=5 "${url}"
            return
        fi
        local path="${url#http://127.0.0.1:18080}"
        docker run --rm --network "container:pencil2-staging-server" --entrypoint bash "${RUNTIME_IMAGE}" \
            -c 'exec 3<>/dev/tcp/127.0.0.1/8080
                printf "GET %s HTTP/1.0\r\nHost: localhost\r\nConnection: close\r\n\r\n" "$1" >&3
                read -r -t 5 protocol status reason <&3
                [[ "${status%$'\''\r'\''}" == 200 ]] && cat <&3' bash "${path}"
    }

    health_body=""
    ready_body=""
    for _ in $(seq 1 30); do
        if health_body="$(fetch_url "http://127.0.0.1:18080/healthz" 2>/dev/null)"; then
            if ready_body="$(fetch_url "http://127.0.0.1:18080/readyz" 2>/dev/null)"; then
                break
            fi
        fi
        sleep 2
    done

    if [[ "${health_body}" != *'"status":"ok"'* && "${health_body}" != *'"status": "ok"'* ]]; then
        echo "ERROR: /healthz did not return status ok." >&2
        printf '%s\n' "${health_body}" >&2
        compose logs pencil2-server >&2 || true
        exit 1
    fi
    if [[ "${health_body}" != *"PostgreSql"* ]]; then
        echo "ERROR: /healthz provider was not PostgreSql: ${health_body}" >&2
        exit 1
    fi
    if [[ "${ready_body}" != *'"status":"ok"'* && "${ready_body}" != *'"status": "ok"'* ]]; then
        echo "ERROR: /readyz did not return status ok." >&2
        printf '%s\n' "${ready_body}" >&2
        compose logs pencil2-server >&2 || true
        exit 1
    fi
    API_STATUS="pass"
    say "API healthz and readyz passed on 127.0.0.1:18080."
    printf '%s\n' "${health_body}" > "${WORK}/reports/healthz.json"
    printf '%s\n' "${ready_body}" > "${WORK}/reports/readyz.json"
fi

HTTPS_STATUS="not-run"
if [[ "${RUN_HTTPS}" == "1" ]]; then
    bash "${SCRIPT_DIR}/verify-https.sh"
    HTTPS_STATUS="pass"
fi

say "Staging verification finished. postgres=${server_version} collation=C/C dry-runs=2 committedDomainRows=0 api=${API_STATUS} backup=${BACKUP_STATUS} https=${HTTPS_STATUS}."
say "Staging stack left running. Stop it with: docker compose -p pencil2staging -f docker-compose.yml -f docker-compose.staging.yml --env-file .env.staging --profile '*' down"
