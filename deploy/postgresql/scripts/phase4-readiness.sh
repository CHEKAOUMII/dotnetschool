#!/usr/bin/env bash
# Phase 4 readiness checklist for ADR-0003. Executable gates only.
# Does not run Pencil2.Migrator migrate, does not start the production stack,
# and does not load a SQLCipher file into the synthetic staging project.
#
#   bash deploy/postgresql/scripts/phase4-readiness.sh
#   bash deploy/postgresql/scripts/phase4-readiness.sh rollback-plan
#
# Real-data modes refuse to run unless PENCIL2_PHASE4_ISOLATED=1 and the
# copy marker exists outside this git checkout and outside the live
# %LOCALAPPDATA%\Pencil2 directory. See deploy/postgresql/phase4-readiness.md.

set -euo pipefail
umask 077
export LC_ALL=C

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
REPO_ROOT="$(cd "${DEPLOY_DIR}/../.." && pwd)"
MARKER_NAME=".pencil2-phase4-isolated-copy"
REPORT_DIR_NAME="phase4-reports"

say() {
    echo "[$(date -u +%FT%TZ)] $*"
}

die() {
    echo "ERROR: $*" >&2
    exit "${2:-1}"
}

is_windows_bash() {
    case "$(uname -s)" in
        MINGW*|MSYS*|CYGWIN*) return 0 ;;
        *) return 1 ;;
    esac
}

to_unix() {
    if command -v cygpath >/dev/null 2>&1; then
        cygpath -u "$1"
    else
        printf '%s' "$1"
    fi
}

fold_path() {
    if is_windows_bash; then
        printf '%s' "${1,,}"
    else
        printf '%s' "$1"
    fi
}

phys_dir() {
    local target
    target="$(to_unix "$1")"
    if [[ ! -d "${target}" ]]; then
        die "not a directory: ${1}"
    fi
    (cd "${target}" && pwd -P)
}

phys_file() {
    local file dir base
    file="$(to_unix "$1")"
    if [[ -L "${file}" ]]; then
        die "refusing symlink: ${1}"
    fi
    if [[ ! -f "${file}" ]]; then
        die "not a regular file: ${1}"
    fi
    dir="$(cd "$(dirname "${file}")" && pwd -P)"
    base="$(basename "${file}")"
    printf '%s/%s' "${dir}" "${base}"
}

path_is_inside() {
    local child parent folded_child folded_parent
    child="$(fold_path "$1")"
    parent="$(fold_path "$2")"
    folded_child="${child%/}"
    folded_parent="${parent%/}"
    [[ "${folded_child}" == "${folded_parent}" || "${folded_child}" == "${folded_parent}/"* ]]
}

require_cmd() {
    if ! command -v "$1" >/dev/null 2>&1; then
        die "required command not found: $1"
    fi
}

print_checklist() {
    cat <<'EOF'
Phase 4 checklist commands (details in deploy/postgresql/phase4-readiness.md):

  bash deploy/postgresql/scripts/phase4-readiness.sh
  bash deploy/postgresql/scripts/phase4-readiness.sh rollback-plan

  export PENCIL2_PHASE4_ISOLATED=1
  export PENCIL2_PHASE4_COPY_ROOT=/path/to/approved-copy
  # Then create "$PENCIL2_PHASE4_COPY_ROOT/.pencil2-phase4-isolated-copy"
  # only on that copy. Do not create it in the live Pencil2 data directory.

  bash deploy/postgresql/scripts/phase4-readiness.sh inventory

  # No repo command unwraps keys.json. Supply the unlocked 32-byte key:
  export PENCIL2_SQLCIPHER_KEY='<base64 of the 32-byte raw key>'
  bash deploy/postgresql/scripts/phase4-readiness.sh preflight \
    --sqlite "$PENCIL2_PHASE4_COPY_ROOT/pencil2.db" \
    --desktop-key-base64-env PENCIL2_SQLCIPHER_KEY

  export PENCIL2_TARGET_POSTGRES_CS='Host=127.0.0.1;Port=5432;Database=pencil2;Username=pencil2_admin;Password=<isolated-admin-password>'
  bash deploy/postgresql/scripts/phase4-readiness.sh schema

  # Record SHOW server_version's major (must be 19 to match production and staging).
  export PENCIL2_PHASE4_OBSERVED_PG_MAJOR=19
  bash deploy/postgresql/scripts/phase4-readiness.sh dry-runs \
    --sqlite "$PENCIL2_PHASE4_COPY_ROOT/pencil2.db" \
    --desktop-key-base64-env PENCIL2_SQLCIPHER_KEY

  bash deploy/postgresql/scripts/phase4-readiness.sh gate
EOF
}

require_fixed() {
    local file="$1"
    local pattern="$2"
    local label="$3"
    if ! grep -E -q -- "${pattern}" "${file}"; then
        die "${label} missing in ${file}"
    fi
}

static_mode() {
    say "Checking deploy/postgresql pins and the migrator commands the checklist calls."
    require_fixed "${DEPLOY_DIR}/docker-compose.yml" '^    image: postgres:19\.0-alpine@sha256:5486f5ec5895b1865a92723024e364ed90d09f3def5380251a0523df50608baa$' "digest-pinned production PostgreSQL 19 image"
    require_fixed "${DEPLOY_DIR}/docker-compose.yml" '^    image: caddy:2-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0$' "digest-pinned Caddy image"
    require_fixed "${DEPLOY_DIR}/Dockerfile.server-runtime" '^FROM mcr\.microsoft\.com/dotnet/aspnet:10\.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 ' "digest-pinned ASP.NET runtime base"
    require_fixed "${DEPLOY_DIR}/docker-compose.yml" '^[[:space:]]*-[[:space:]]*pgdata:/var/lib/postgresql[[:space:]]*$' "production pgdata mount at /var/lib/postgresql"
    require_fixed "${DEPLOY_DIR}/docker-compose.yml" '^[[:space:]]*name:[[:space:]]*pencil2_pg19_data[[:space:]]*$' "production pgdata volume name pencil2_pg19_data"
    require_fixed "${DEPLOY_DIR}/docker-compose.staging.yml" '^    image: postgres:19\.0-alpine@sha256:5486f5ec5895b1865a92723024e364ed90d09f3def5380251a0523df50608baa$' "digest-pinned staging PostgreSQL 19 image"
    require_fixed "${DEPLOY_DIR}/docker-compose.staging.yml" '^[[:space:]]*-[[:space:]]*pgdata:/var/lib/postgresql[[:space:]]*$' "staging pgdata mount at /var/lib/postgresql"
    require_fixed "${DEPLOY_DIR}/docker-compose.staging.yml" '^[[:space:]]*name:[[:space:]]*pencil2_staging_pg19_data[[:space:]]*$' "staging pgdata volume name pencil2_staging_pg19_data"
    if grep -E -q 'pgdata:/var/lib/postgresql/data' "${DEPLOY_DIR}/docker-compose.yml" "${DEPLOY_DIR}/docker-compose.staging.yml"; then
        die "compose files must mount pgdata at /var/lib/postgresql, not /var/lib/postgresql/data"
    fi
    require_fixed "${DEPLOY_DIR}/Caddyfile.staging" '^[[:space:]]*tls internal$' "staging tls internal"
    require_fixed "${DEPLOY_DIR}/Caddyfile" '^[[:space:]]*admin off$' "disabled Caddy admin endpoint"
    local caddyfile
    for caddyfile in Caddyfile Caddyfile.staging; do
        require_fixed "${DEPLOY_DIR}/${caddyfile}" '^[[:space:]]*method POST$' "staged-upload method"
        require_fixed "${DEPLOY_DIR}/${caddyfile}" '^[[:space:]]*path /api/v1/imports/stage$' "exact staged-upload route"
        require_fixed "${DEPLOY_DIR}/${caddyfile}" '^[[:space:]]*max_size 30000000$' "default request-body limit"
        require_fixed "${DEPLOY_DIR}/${caddyfile}" '^[[:space:]]*max_size 53477376$' "multipart staged-upload overhead limit"
    done
    if grep -E -q '^[[:space:]]*tls internal$' "${DEPLOY_DIR}/Caddyfile"; then
        die "production Caddyfile gained an active tls internal directive"
    fi
    require_fixed "${DEPLOY_DIR}/docker-compose.staging.yml" '127\.0\.0\.1:\$\{PENCIL2_HTTPS_PORT:-18443\}:443' "loopback Caddy publish"
    require_fixed "${SCRIPT_DIR}/verify-staging.sh" '!= 19\.\*' "staging major-version guard"
    require_fixed "${SCRIPT_DIR}/verify-https.sh" --resolve "curl --resolve HTTPS check"
    require_fixed "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/Program.cs" 'Pencil2\.Migrator preflight --sqlite' "migrator preflight usage"
    require_fixed "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/Program.cs" 'Pencil2\.Migrator dry-run[[:space:]]+--sqlite' "migrator dry-run usage"
    require_fixed "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/Program.cs" 'Pencil2\.Migrator migrate[[:space:]]+--sqlite' "migrator migrate usage"
    require_fixed "${REPO_ROOT}/dotnet/tools/Pencil2.StagingVerify/Program.cs" 'Pencil2\.StagingVerify apply-schema' "apply-schema usage"
    require_fixed "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/SqliteToPostgresMigrator.cs" 'RollbackAsync' "dry-run transaction rollback"
    require_fixed "${REPO_ROOT}/dotnet/src/Pencil2.App/Services/AppHostFactory.cs" 'pencil2\.db' "default database file name"
    require_fixed "${REPO_ROOT}/dotnet/src/Pencil2.Infrastructure/Encryption/EncryptionOptions.cs" '= "keys\.json"' "keys.json file name"
    require_fixed "${REPO_ROOT}/dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs" 'bool Enabled = false' "ServerPilot default off"
    if grep -R -q --include='*.cs' -e 'keys.json' "${REPO_ROOT}/dotnet/src/Pencil2.Migrator"; then
        die "Pencil2.Migrator now references keys.json; the checklist's key step is stale"
    fi

    local script
    for script in verify-staging.sh verify-https.sh verify-restore.sh verify-production-config.sh backup.sh harden-postgresql.sh phase4-readiness.sh; do
        bash -n "${SCRIPT_DIR}/${script}"
    done

    if command -v docker >/dev/null 2>&1; then
        check_rendered_compose
    else
        echo "BLOCKER: docker was not found. docker compose config was not rendered, and scripts/verify-https.sh was not executed."
    fi

    say "Static checks passed. Production and synthetic staging use verified image digests, PostgreSQL 19, and distinct pgdata volumes."
    print_checklist
}

check_rendered_compose() {
    local python_cmd=python
    if ! command -v "${python_cmd}" >/dev/null 2>&1; then
        python_cmd=python3
    fi
    require_cmd "${python_cmd}"
    local staging_json production_json staging_err production_err
    staging_json="$(mktemp)"
    production_json="$(mktemp)"
    staging_err="$(mktemp)"
    production_err="$(mktemp)"
    say "Rendering staging and production compose config. This does not start containers."
    if ! env -u COMPOSE_FILE -u COMPOSE_PROJECT_NAME \
        docker compose -p pencil2stagingcfg \
        -f "${DEPLOY_DIR}/docker-compose.yml" \
        -f "${DEPLOY_DIR}/docker-compose.staging.yml" \
        --env-file "${DEPLOY_DIR}/.env.staging.example" \
        --profile edge \
        config --format json > "${staging_json}" 2> "${staging_err}"; then
        cat "${staging_err}" >&2
        die "staging docker compose config failed"
    fi
    if ! env -u COMPOSE_FILE -u COMPOSE_PROJECT_NAME \
        PENCIL2_SERVER_IMAGE=pencil2-server:config-render docker compose -p pencil2prodcfg \
        -f "${DEPLOY_DIR}/docker-compose.yml" \
        --env-file "${DEPLOY_DIR}/.env.example" \
        config --format json > "${production_json}" 2> "${production_err}"; then
        cat "${production_err}" >&2
        die "production docker compose config failed"
    fi
    local expected_port
    expected_port="$(sed -n 's/^PENCIL2_HTTPS_PORT=//p' "${DEPLOY_DIR}/.env.staging.example" | head -n 1 | tr -d '\r')"
    expected_port="${expected_port:-18443}"
    "${python_cmd}" - "${staging_json}" "${production_json}" "${expected_port}" <<'PY'
import json
import sys

staging = json.load(open(sys.argv[1], encoding="utf-8"))
production = json.load(open(sys.argv[2], encoding="utf-8"))
expected_port = sys.argv[3]

def ports(service):
    return service.get("ports") or []

def binds(service):
    found = []
    for volume in service.get("volumes") or []:
        if isinstance(volume, str):
            found.append(volume)
        elif isinstance(volume, dict):
            found.append(str(volume.get("source", "")))
    return found

def pgdata_targets(service):
    targets = []
    for volume in service.get("volumes") or []:
        if isinstance(volume, str):
            parts = volume.split(":")
            if len(parts) >= 2 and parts[0] == "pgdata":
                targets.append(parts[1])
        elif isinstance(volume, dict):
            if volume.get("source") == "pgdata":
                targets.append(str(volume.get("target", "")))
    return targets

def volume_name(config, logical_name):
    return ((config.get("volumes") or {}).get(logical_name) or {}).get("name")

stage_pg = staging["services"]["postgres"]
stage_caddy = staging["services"]["caddy"]
expected_pg = "postgres:19.0-alpine@sha256:5486f5ec5895b1865a92723024e364ed90d09f3def5380251a0523df50608baa"
expected_caddy = "caddy:2-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0"
if stage_pg.get("image") != expected_pg:
    raise SystemExit(f"staging postgres image is {stage_pg.get('image')!r}")
if pgdata_targets(stage_pg) != ["/var/lib/postgresql"]:
    raise SystemExit(f"staging pgdata mount targets are {pgdata_targets(stage_pg)!r}")
stage_pg_vol = volume_name(staging, "pgdata")
if stage_pg_vol != "pencil2_staging_pg19_data":
    raise SystemExit(f"staging pgdata volume name is {stage_pg_vol!r}")
if ports(stage_pg):
    raise SystemExit(f"staging postgres published ports: {ports(stage_pg)!r}")
caddy_ports = ports(stage_caddy)
if len(caddy_ports) != 1:
    raise SystemExit(f"staging caddy ports: {caddy_ports!r}")
binding = caddy_ports[0]
if binding.get("host_ip") != "127.0.0.1":
    raise SystemExit(f"staging caddy host_ip is {binding.get('host_ip')!r}")
if str(binding.get("published")) != expected_port:
    raise SystemExit(f"staging caddy published port is {binding.get('published')!r}")
if int(binding.get("target")) != 443:
    raise SystemExit(f"staging caddy target port is {binding.get('target')!r}")
if "edge" not in (stage_caddy.get("profiles") or []):
    raise SystemExit("staging caddy is not behind the edge profile")
if not any(item.replace("\\", "/").endswith("Caddyfile.staging") for item in binds(stage_caddy)):
    raise SystemExit(f"staging caddy volumes do not mount Caddyfile.staging: {binds(stage_caddy)!r}")

prod_pg = production["services"]["postgres"]
prod_caddy = production["services"]["caddy"]
if prod_pg.get("image") != expected_pg:
    raise SystemExit(f"production postgres image is {prod_pg.get('image')!r}")
if pgdata_targets(prod_pg) != ["/var/lib/postgresql"]:
    raise SystemExit(f"production pgdata mount targets are {pgdata_targets(prod_pg)!r}")
prod_pg_vol = volume_name(production, "pgdata")
if prod_pg_vol != "pencil2_pg19_data":
    raise SystemExit(f"production pgdata volume name is {prod_pg_vol!r}")
if ports(prod_pg):
    raise SystemExit(f"production postgres published ports: {ports(prod_pg)!r}")
published = sorted(str(item.get("published")) for item in ports(prod_caddy))
if "80" not in published or "443" not in published:
    raise SystemExit(f"production caddy published ports changed: {published!r}")
if prod_caddy.get("image") != expected_caddy:
    raise SystemExit(f"production Caddy image is {prod_caddy.get('image')!r}")
for label, service in (("postgres", prod_pg), ("caddy", prod_caddy), ("server", production["services"]["pencil2-server"])):
    if service.get("read_only") is not True:
        raise SystemExit(f"{label} is not read_only")
    if "ALL" not in (service.get("cap_drop") or []):
        raise SystemExit(f"{label} did not drop all capabilities")
    if "no-new-privileges:true" not in (service.get("security_opt") or []):
        raise SystemExit(f"{label} lacks no-new-privileges")
if prod_pg.get("networks") and set(prod_pg["networks"]) != {"pencil2_internal"}:
    raise SystemExit(f"production postgres networks changed: {prod_pg.get('networks')!r}")
print("rendered_compose=pass")
PY
    rm -f "${staging_json}" "${production_json}" "${staging_err}" "${production_err}"
}

refuse_staging_shell() {
    if [[ "${STAGING_SYNTHETIC_ONLY:-}" == "1" ]]; then
        die "refusing a Phase 4 data command while STAGING_SYNTHETIC_ONLY=1. Staging stays synthetic."
    fi
    if [[ "${COMPOSE_PROJECT_NAME:-}" == "pencil2staging" ]]; then
        die "refusing a Phase 4 data command in the pencil2staging compose project."
    fi
    if [[ "${PENCIL2_PHASE4_ISOLATED:-}" != "1" ]]; then
        die "set PENCIL2_PHASE4_ISOLATED=1 only in the approved isolated environment."
    fi
}

refuse_live_or_repo_copy() {
    local copy_phys repo_phys candidate unix_candidate
    copy_phys="$(phys_dir "${PENCIL2_PHASE4_COPY_ROOT}")"
    repo_phys="$(phys_dir "${REPO_ROOT}")"
    if path_is_inside "${copy_phys}" "${repo_phys}"; then
        die "PENCIL2_PHASE4_COPY_ROOT must not be inside the git checkout (${REPO_ROOT})."
    fi
    if [[ -d "${DEPLOY_DIR}/.staging-work" ]]; then
        if path_is_inside "${copy_phys}" "$(phys_dir "${DEPLOY_DIR}/.staging-work")"; then
            die "PENCIL2_PHASE4_COPY_ROOT must not be the synthetic .staging-work directory."
        fi
    fi

    local live_candidates=()
    if [[ -n "${LOCALAPPDATA:-}" ]]; then
        live_candidates+=("${LOCALAPPDATA}/Pencil2")
    fi
    if [[ -n "${APPDATA:-}" ]]; then
        live_candidates+=("${APPDATA}/Pencil2")
    fi
    if [[ -n "${XDG_DATA_HOME:-}" ]]; then
        live_candidates+=("${XDG_DATA_HOME}/Pencil2")
    fi
    if [[ -n "${HOME:-}" ]]; then
        live_candidates+=("${HOME}/.local/share/Pencil2")
    fi
    for candidate in "${live_candidates[@]}"; do
        unix_candidate="$(to_unix "${candidate}")"
        if [[ -d "${unix_candidate}" ]] && path_is_inside "${copy_phys}" "$(phys_dir "${unix_candidate}")"; then
            die "refusing the live Pencil2 data directory: ${candidate}"
        fi
    done

    if [[ -L "${PENCIL2_PHASE4_COPY_ROOT}/${MARKER_NAME}" ]]; then
        die "refusing a symlinked copy marker."
    fi
    if [[ ! -f "${PENCIL2_PHASE4_COPY_ROOT}/${MARKER_NAME}" ]]; then
        die "missing ${PENCIL2_PHASE4_COPY_ROOT}/${MARKER_NAME}. Create that marker only after the directory is a copy, not in the live data directory. This script does not create it."
    fi
}

require_copy() {
    if [[ -z "${PENCIL2_PHASE4_COPY_ROOT:-}" ]]; then
        die "set PENCIL2_PHASE4_COPY_ROOT to the approved copy."
    fi
    refuse_staging_shell
    refuse_live_or_repo_copy
}

report_dir() {
    printf '%s/%s' "${PENCIL2_PHASE4_COPY_ROOT}" "${REPORT_DIR_NAME}"
}

clear_version_record() {
    local record="$1/postgres-version.txt"
    if [[ -L "${record}" ]]; then
        die "refusing symlinked PostgreSQL version record."
    fi
    : > "${record}"
}

relative_to_copy() {
    local file_phys copy_phys folded_file folded_copy
    file_phys="$(phys_file "$1")"
    copy_phys="$(phys_dir "${PENCIL2_PHASE4_COPY_ROOT}")"
    folded_file="$(fold_path "${file_phys}")"
    folded_copy="$(fold_path "${copy_phys}")"
    if [[ "${folded_file}" != "${folded_copy}/"* ]]; then
        die "path is outside PENCIL2_PHASE4_COPY_ROOT: $1"
    fi
    printf '%s' "${file_phys#"${copy_phys}/"}" | tr '\\' '/'
}

require_loopback_postgres() {
    local cs host server chosen
    cs="${PENCIL2_TARGET_POSTGRES_CS:-}"
    if [[ -z "${cs}" ]]; then
        die "PENCIL2_TARGET_POSTGRES_CS is empty."
    fi
    case "${cs}" in
        postgres://*|postgresql://*)
            die "URI connection strings are refused. Use Host=127.0.0.1;..."
            ;;
    esac
    host="$(printf '%s' "${cs}" | tr ';' '\n' | sed -n 's/^[Hh][Oo][Ss][Tt][[:space:]]*=[[:space:]]*//p' | head -n 1 | tr -d '\r[:space:]')"
    server="$(printf '%s' "${cs}" | tr ';' '\n' | sed -n 's/^[Ss][Ee][Rr][Vv][Ee][Rr][[:space:]]*=[[:space:]]*//p' | head -n 1 | tr -d '\r[:space:]')"
    if [[ -n "${host}" && -n "${server}" && "${host}" != "${server}" ]]; then
        die "Host and Server disagree in PENCIL2_TARGET_POSTGRES_CS."
    fi
    chosen="${host:-${server}}"
    case "${chosen}" in
        127.0.0.1|localhost|::1) ;;
        *)
            die "Phase 4 PostgreSQL host must be loopback. Refusing host '${chosen:-empty}'."
            ;;
    esac
}

parse_sqlite_args() {
    SQLITE_PATH=""
    EXTRA_ARGS=()
    local key_count=0
    local args=("$@")
    local i=0 arg env_name batch
    if [[ ${#args[@]} -eq 0 ]]; then
        die "pass --sqlite <path inside the approved copy>." 2
    fi
    while [[ "${i}" -lt ${#args[@]} ]]; do
        arg="${args[$i]}"
        case "${arg}" in
            --sqlite)
                i=$((i + 1))
                SQLITE_PATH="${args[$i]:-}"
                if [[ -z "${SQLITE_PATH}" ]]; then
                    die "--sqlite requires a path." 2
                fi
                ;;
            --desktop-key-base64-env|--passphrase-env|--raw-hex-key-env)
                i=$((i + 1))
                env_name="${args[$i]:-}"
                if [[ ! "${env_name}" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]]; then
                    die "key environment name is not an identifier." 2
                fi
                if [[ -z "${!env_name:-}" ]]; then
                    die "${env_name} is empty. The value is not printed." 2
                fi
                key_count=$((key_count + 1))
                EXTRA_ARGS+=("${arg}" "${env_name}")
                ;;
            --batch-size)
                i=$((i + 1))
                batch="${args[$i]:-}"
                if [[ ! "${batch}" =~ ^[1-9][0-9]*$ ]]; then
                    die "--batch-size must be a positive integer." 2
                fi
                EXTRA_ARGS+=("--batch-size" "${batch}")
                ;;
            --apply-migrations|--truncate-target|--report-out|--postgres-env|migrate)
                die "this checklist does not accept ${arg}." 2
                ;;
            *)
                die "unexpected argument: ${arg}" 2
                ;;
        esac
        i=$((i + 1))
    done
    if [[ -z "${SQLITE_PATH}" ]]; then
        die "--sqlite is required." 2
    fi
    if [[ "${key_count}" -gt 1 ]]; then
        die "pass at most one SQLCipher key option." 2
    fi
    if [[ "${key_count}" -eq 0 ]]; then
        echo "WARNING: no key option was passed. Production files need --desktop-key-base64-env. This repo has no command that unwraps keys.json." >&2
    fi
    SQLITE_RELATIVE="$(relative_to_copy "${SQLITE_PATH}")"
}

run_dotnet() {
    require_cmd dotnet
    dotnet run --project "$1" -c Release --no-launch-profile -- "${@:2}"
}

inventory_mode() {
    require_copy
    local reports db_file rel sidecar sidecars
    reports="$(report_dir)"
    mkdir -p "${reports}"

    local link
    while IFS= read -r -d '' link; do
        die "refusing symlink database: ${link}"
    done < <(find "${PENCIL2_PHASE4_COPY_ROOT}" -type l \( -name '*.db' -o -name 'keys.json' \) -print0)

    local db_lines=() backup_lines=() key_lines=() sidecar_lines=()
    while IFS= read -r -d '' db_file; do
        rel="$(relative_to_copy "${db_file}")"
        case "${rel}" in
            "${REPORT_DIR_NAME}/"*|backups/*|backup/*|*/backups/*|*/backup/*)
                backup_lines+=("${rel}")
                continue
                ;;
        esac
        db_lines+=("${rel}")
        for sidecar in "${db_file}-wal" "${db_file}-shm" "${db_file}-journal"; do
            if [[ -f "${sidecar}" && ! -L "${sidecar}" ]]; then
                sidecar_lines+=("$(relative_to_copy "${sidecar}")")
            elif [[ -L "${sidecar}" ]]; then
                die "refusing symlink sidecar: ${sidecar}"
            fi
        done
    done < <(find "${PENCIL2_PHASE4_COPY_ROOT}" -type f -name '*.db' -print0)

    while IFS= read -r -d '' db_file; do
        rel="$(relative_to_copy "${db_file}")"
        case "${rel}" in
            "${REPORT_DIR_NAME}/"*|backups/*|backup/*|*/backups/*|*/backup/*) continue ;;
        esac
        key_lines+=("${rel}")
    done < <(find "${PENCIL2_PHASE4_COPY_ROOT}" -type f -name 'keys.json' -print0)

    local sorted_dbs=()
    if [[ ${#db_lines[@]} -gt 0 ]]; then
        while IFS= read -r rel; do
            sorted_dbs+=("${rel}")
        done < <(printf '%s\n' "${db_lines[@]}" | LC_ALL=C sort)
    fi

    local classification blocker count
    count="${#sorted_dbs[@]}"
    blocker=""
    if [[ "${count}" -eq 0 ]]; then
        classification="none"
        blocker="no *.db file in the approved copy (sidecars and backup copies are not sources)"
    elif [[ "${count}" -eq 1 ]]; then
        classification="single"
    else
        classification="multiple"
        blocker="Pencil2.Migrator accepts one --sqlite file and does not merge sources"
    fi

    {
        printf 'classification=%s\n' "${classification}"
        printf 'database_count=%s\n' "${count}"
        local index=0
        for rel in "${sorted_dbs[@]}"; do
            index=$((index + 1))
            printf 'database_%s=%s\n' "${index}" "${rel}"
        done
        printf 'keys_json_count=%s\n' "${#key_lines[@]}"
        for rel in "${key_lines[@]}"; do
            printf 'keys_json=%s\n' "${rel}"
        done
        printf 'sidecar_count=%s\n' "${#sidecar_lines[@]}"
        for rel in "${sidecar_lines[@]}"; do
            printf 'sidecar=%s\n' "${rel}"
        done
        printf 'backup_db_count=%s\n' "${#backup_lines[@]}"
        for rel in "${backup_lines[@]}"; do
            printf 'backup_db=%s\n' "${rel}"
        done
        printf 'blocker=%s\n' "${blocker}"
    } > "${reports}/inventory.txt"

    say "Inventory ${classification}; database_count=${count}; keys_json_count=${#key_lines[@]}; backup_db_count=${#backup_lines[@]}. Report: ${reports}/inventory.txt"
    if [[ "${classification}" == "none" ]]; then
        exit 1
    fi
    if [[ "${classification}" == "multiple" ]]; then
        say "Multiple source files. Dry-run one chosen file only after PENCIL2_PHASE4_CHOSEN_SOURCE and PENCIL2_PHASE4_EXCLUDE_ACK=1. Excluded files stay in the rollback set. This script does not delete them."
        exit 3
    fi
}

preflight_mode() {
    require_copy
    parse_sqlite_args "$@"
    local reports summary
    reports="$(report_dir)"
    mkdir -p "${reports}"
    clear_version_record "${reports}"
    printf 'sqlite_relative=%s\n' "${SQLITE_RELATIVE}" > "${reports}/source.txt"
    summary="${reports}/preflight.summary.json"
    say "SQLCipher preflight for ${SQLITE_RELATIVE}. The report stays in the approved copy."
    run_dotnet "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/Pencil2.Migrator.csproj" \
        preflight --sqlite "${SQLITE_PATH}" "${EXTRA_ARGS[@]}" \
        --report-out "${reports}/preflight.json" | tee "${summary}"
    say "Preflight summary: ${summary}"
}

schema_mode() {
    refuse_staging_shell
    require_loopback_postgres
    if [[ $# -ne 0 ]]; then
        die "schema takes no arguments." 2
    fi
    say "Applying 0001_PostgreSqlBaseline on the loopback isolated database with Pencil2.StagingVerify apply-schema."
    run_dotnet "${REPO_ROOT}/dotnet/tools/Pencil2.StagingVerify/Pencil2.StagingVerify.csproj" apply-schema
}

summary_has() {
    local file="$1"
    local pattern="$2"
    grep -E -q -- "${pattern}" "${file}"
}

assert_preflight_summary() {
    local summary="$1"
    [[ -f "${summary}" ]] || die "missing ${summary}. Run preflight first."
    summary_has "${summary}" '"command": "preflight"' || die "preflight summary command was not preflight."
    summary_has "${summary}" '"passed": true' || die "preflight did not pass."
    summary_has "${summary}" '"isSqlCipherEncrypted": true' || die "preflight did not report a SQLCipher database."
    summary_has "${summary}" '"foreignKeyViolationCount": 0' || die "preflight foreign-key count was not 0."
    summary_has "${summary}" '"errorCount": 0' || die "preflight reported errors."
}

assert_dry_run_summary() {
    local summary="$1"
    local label="$2"
    [[ -f "${summary}" ]] || die "missing ${summary}."
    summary_has "${summary}" '"command": "dry-run"' || die "${label} command was not dry-run."
    summary_has "${summary}" '"succeeded": true' || die "${label} did not succeed."
    summary_has "${summary}" '"wasDryRun": true' || die "${label} was not a dry-run."
    summary_has "${summary}" '"reconciliation100PercentMatch": true' || die "${label} was not a 100% reconciliation."
    summary_has "${summary}" '"sequencesSynchronized": 0' || die "${label} synchronized sequences."
    summary_has "${summary}" '"errorCount": 0' || die "${label} reported errors."
    local copied
    copied="$(sed -n 's/.*"totalRowsCopied": \([0-9][0-9]*\).*/\1/p' "${summary}" | head -n 1)"
    if [[ -z "${copied}" || "${copied}" -lt 1 ]]; then
        die "${label} copied no rows. A zero-row result is not a real-data dry run."
    fi
}

dry_runs_mode() {
    require_copy
    parse_sqlite_args "$@"
    require_loopback_postgres
    require_observed_version
    local reports summary
    reports="$(report_dir)"
    summary="${reports}/preflight.summary.json"
    assert_preflight_summary "${summary}"
    if [[ ! -f "${reports}/source.txt" ]]; then
        die "missing ${reports}/source.txt. Run preflight first."
    fi
    local recorded
    recorded="$(sed -n 's/^sqlite_relative=//p' "${reports}/source.txt" | head -n 1 | tr -d '\r')"
    if [[ "${recorded}" != "${SQLITE_RELATIVE}" ]]; then
        die "dry-run source ${SQLITE_RELATIVE} does not match preflight source ${recorded}."
    fi
    clear_version_record "${reports}"
    say "Dry-run 1 of 2 for ${SQLITE_RELATIVE}. The migrator rolls the PostgreSQL transaction back."
    run_dotnet "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/Pencil2.Migrator.csproj" \
        dry-run --sqlite "${SQLITE_PATH}" "${EXTRA_ARGS[@]}" \
        --report-out "${reports}/dry-run-1.json" | tee "${reports}/dry-run-1.summary.json"
    assert_dry_run_summary "${reports}/dry-run-1.summary.json" "dry-run 1"
    say "Dry-run 2 of 2 for ${SQLITE_RELATIVE}."
    run_dotnet "${REPO_ROOT}/dotnet/src/Pencil2.Migrator/Pencil2.Migrator.csproj" \
        dry-run --sqlite "${SQLITE_PATH}" "${EXTRA_ARGS[@]}" \
        --report-out "${reports}/dry-run-2.json" | tee "${reports}/dry-run-2.summary.json"
    assert_dry_run_summary "${reports}/dry-run-2.summary.json" "dry-run 2"
    if ! cmp -s "${reports}/dry-run-1.summary.json" "${reports}/dry-run-2.summary.json"; then
        die "the two dry-run summaries differ."
    fi
    record_accepted_version
    say "Both dry-run summaries match at 100% reconciliation. No migrate command was run."
}

chosen_source_ok() {
    local inventory="$1"
    local classification count chosen listed
    classification="$(sed -n 's/^classification=//p' "${inventory}" | head -n 1 | tr -d '\r')"
    count="$(sed -n 's/^database_count=//p' "${inventory}" | head -n 1 | tr -d '\r')"
    if [[ "${classification}" == "single" && "${count}" == "1" ]]; then
        listed="$(sed -n 's/^database_1=//p' "${inventory}" | head -n 1 | tr -d '\r')"
        if [[ -n "${PENCIL2_PHASE4_CHOSEN_SOURCE:-}" && "${PENCIL2_PHASE4_CHOSEN_SOURCE}" != "${listed}" ]]; then
            die "PENCIL2_PHASE4_CHOSEN_SOURCE does not match the single inventoried file ${listed}."
        fi
        CHOSEN_RELATIVE="${listed}"
        return 0
    fi
    if [[ "${classification}" != "multiple" ]]; then
        die "inventory classification is ${classification:-missing}."
    fi
    if [[ "${PENCIL2_PHASE4_EXCLUDE_ACK:-}" != "1" || -z "${PENCIL2_PHASE4_CHOSEN_SOURCE:-}" ]]; then
        die "multiple source files and no single chosen source. Set PENCIL2_PHASE4_CHOSEN_SOURCE to one inventoried path and PENCIL2_PHASE4_EXCLUDE_ACK=1. Excluded files are not migrated."
    fi
    chosen="${PENCIL2_PHASE4_CHOSEN_SOURCE}"
    local found=0 listed line
    while IFS= read -r line; do
        case "${line}" in
            database_[0-9]*=*)
                listed="${line#*=}"
                if [[ "${listed}" == "${chosen}" ]]; then
                    found=1
                fi
                ;;
        esac
    done < "${inventory}"
    if [[ "${found}" != "1" ]]; then
        die "PENCIL2_PHASE4_CHOSEN_SOURCE is not one of the inventoried database files."
    fi
    CHOSEN_RELATIVE="${chosen}"
}

require_observed_version() {
    local major="${PENCIL2_PHASE4_OBSERVED_PG_MAJOR:-}"
    if [[ "${major}" != "19" ]]; then
        die "set PENCIL2_PHASE4_OBSERVED_PG_MAJOR=19 from SHOW server_version on the isolated loopback database. Any other major version (got '${major:-empty}') is rejected."
    fi
}

record_accepted_version() {
    local reports
    reports="$(report_dir)"
    cat > "${reports}/postgres-version.txt" <<EOF
observed_major=${PENCIL2_PHASE4_OBSERVED_PG_MAJOR}
accepted_major=19
production_major=19
staging_major=19
version_decision=accepted
EOF
}

signoff_field() {
    local key="$1"
    local file="$2"
    local values=()
    mapfile -t values < <(sed -n "s/^${key}:[[:space:]]*//p" "${file}" | tr -d '\r')
    if [[ "${#values[@]}" -gt 1 ]]; then
        die "sign-off repeats '${key}'."
    fi
    printf '%s' "${values[0]:-}"
}

gate_mode() {
    require_copy
    local reports inventory source_rel
    reports="$(report_dir)"
    inventory="${reports}/inventory.txt"
    [[ -f "${inventory}" ]] || die "missing ${inventory}. Run inventory first."
    chosen_source_ok "${inventory}"
    [[ -f "${reports}/source.txt" ]] || die "missing ${reports}/source.txt. Run preflight first."
    source_rel="$(sed -n 's/^sqlite_relative=//p' "${reports}/source.txt" | head -n 1 | tr -d '\r')"
    if [[ "${source_rel}" != "${CHOSEN_RELATIVE}" ]]; then
        die "preflight source ${source_rel} does not match the inventoried source ${CHOSEN_RELATIVE}."
    fi
    assert_preflight_summary "${reports}/preflight.summary.json"
    assert_dry_run_summary "${reports}/dry-run-1.summary.json" "dry-run 1"
    assert_dry_run_summary "${reports}/dry-run-2.summary.json" "dry-run 2"
    if ! cmp -s "${reports}/dry-run-1.summary.json" "${reports}/dry-run-2.summary.json"; then
        die "the two dry-run summaries differ."
    fi
    if [[ -n "${PENCIL2_PHASE4_OBSERVED_PG_MAJOR:-}" ]]; then
        require_observed_version
    fi
    local version_record="${reports}/postgres-version.txt"
    if [[ ! -f "${version_record}" || -L "${version_record}" ]] ||
        [[ "$(sed -n 's/^observed_major=//p' "${version_record}" | tr -d '\r')" != "19" ]]; then
        die "dry-run evidence is missing a recorded PostgreSQL major version of 19."
    fi
    say "Automated data gates passed for ${CHOSEN_RELATIVE} on PostgreSQL 19."

    local signoff="${reports}/signoff.txt"
    if [[ -L "${signoff}" ]]; then
        die "refusing symlinked sign-off file: ${signoff}"
    fi
    if [[ ! -f "${signoff}" ]]; then
        say "Human sign-off file is absent (${signoff}). Cutover is not authorized."
        exit 11
    fi
    if [[ "${version_record}" -nt "${signoff}" ]]; then
        die "sign-off predates the dry-run version record. Review the current evidence before signing."
    fi
    local decision name window window_utc now
    decision="$(signoff_field decision "${signoff}")"
    name="$(signoff_field name "${signoff}")"
    window="$(signoff_field rollback_window_ends "${signoff}")"
    if [[ "${decision}" == "no-go" ]]; then
        die "sign-off records No-Go."
    fi
    if [[ "${decision}" != "go" ]]; then
        die "sign-off decision must be 'go' or 'no-go'."
    fi
    if [[ -z "${name}" || "${#name}" -gt 200 || "${name}" == *";"* || "${name}" == *"Password"* ]]; then
        die "sign-off name is missing or unusable."
    fi
    if [[ ! "${window}" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]]; then
        die "sign-off rollback_window_ends must be UTC ISO-8601, for example 2026-12-20T18:00:00Z."
    fi
    if ! window_utc="$(date -u -d "${window}" +%Y-%m-%dT%H:%M:%SZ 2>/dev/null)" || [[ "${window_utc}" != "${window}" ]]; then
        die "sign-off rollback_window_ends is not a valid UTC date and time."
    fi
    now="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    if [[ "${window}" < "${now}" || "${window}" == "${now}" ]]; then
        die "rollback window ${window} has already ended."
    fi
    say "Sign-off go from ${name} is recorded. Rollback window ends ${window}. PostgreSQL 19 readiness gate passed. This checklist stays read-only and does not run migrate."
    return 0
}

rollback_plan() {
    cat <<'EOF'
Phase 4 rollback plan. This command prints the plan and executes none of it.

While readiness is in progress:
- Pencil2.Migrator dry-run rolls back its PostgreSQL transaction and leaves sequencesSynchronized at 0. SqliteToPostgresMigrator does that before any sequence synchronization.
- Do not run Pencil2.Migrator migrate. This checklist has no migrate mode.
- The workstation system of record stays the live SQLCipher file %LOCALAPPDATA%\Pencil2\pencil2.db and keys.json beside it. Do not delete either file, and do not delete excluded extra database files.
- Leave ServerPilot:Enabled false (that is the ServerPilotOptions default) so the desktop keeps local SQLCipher mode.
- Synthetic staging (pencil2staging, STAGING_SYNTHETIC_ONLY=1, PostgreSQL 19) is not a rollback target and must not receive the school copy.

This repo does not publish PostgreSQL on the host. docker-compose.yml and docker-compose.staging.yml both keep 5432 unpublished. The approved isolated database is an operator-provided loopback listener. This checklist will not start one.

If a future migrate on that isolated listener committed and must be undone, verify the pre-window backup and restore into a fresh destination in the isolated environment. Use the checksum, decryption, and restore steps in deploy/postgresql/README.md section 7. scripts/verify-restore.sh checks a disposable database. Do not point those commands at the pencil2staging project.

Stop the cutover server only on that host, and only when a person is aborting the window:
  docker compose --profile app stop pencil2-server
Do not run that against the synthetic staging project as a rollback of school data.

PostgreSQL 19 (postgres:19.0-alpine) is the accepted production and staging major version; production uses volume pencil2_pg19_data and synthetic staging uses pencil2_staging_pg19_data. Cutover still requires a passing gate with valid Go sign-off and is never executed by this checklist.
EOF
}

main() {
    local mode="${1:-static}"
    if [[ $# -gt 0 ]]; then
        shift
    fi
    case "${mode}" in
        -h|--help|help)
            sed -n '2,12p' "$0"
            print_checklist
            ;;
        static)
            if [[ $# -ne 0 ]]; then
                die "static takes no arguments." 2
            fi
            static_mode
            ;;
        inventory)
            if [[ $# -ne 0 ]]; then
                die "inventory takes no arguments." 2
            fi
            inventory_mode
            ;;
        preflight)
            preflight_mode "$@"
            ;;
        schema)
            schema_mode "$@"
            ;;
        dry-runs)
            dry_runs_mode "$@"
            ;;
        gate)
            if [[ $# -ne 0 ]]; then
                die "gate takes no arguments." 2
            fi
            gate_mode
            ;;
        rollback-plan)
            if [[ $# -ne 0 ]]; then
                die "rollback-plan takes no arguments." 2
            fi
            rollback_plan
            ;;
        migrate)
            die "this checklist does not run Pencil2.Migrator migrate." 2
            ;;
        *)
            die "unknown mode '${mode}'. Use static, inventory, preflight, schema, dry-runs, gate, or rollback-plan." 2
            ;;
    esac
}

main "$@"
