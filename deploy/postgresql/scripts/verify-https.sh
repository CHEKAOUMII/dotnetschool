#!/usr/bin/env bash
# Synthetic HTTPS acceptance for the staging Caddy edge (ADR-0003).
# Publishes Caddy on 127.0.0.1 only, trusts the local CA from the staging
# volume, and requests https://$PENCIL2_DOMAIN:$PENCIL2_HTTPS_PORT/healthz
# with curl --resolve so the hostname is not looked up in DNS.
#
# Usage (Ubuntu or Git Bash), after scripts/verify-staging.sh has started
# pencil2-staging-server:
#   bash deploy/postgresql/scripts/verify-https.sh
#
# Refuses to run unless STAGING_SYNTHETIC_ONLY=1. Does not edit hosts, DNS,
# or firewall rules, and does not start the production compose project.

set -euo pipefail
umask 077

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
ENV_STAGING="${DEPLOY_DIR}/.env.staging"
WORK="${DEPLOY_DIR}/.staging-work"
CA_FILE="${WORK}/caddy-local-root.crt"
REPORT="${WORK}/reports/https-acceptance.txt"
HEADERS="${WORK}/reports/https-headers.txt"
BODY="${WORK}/reports/https-healthz.json"
SCLIENT="${WORK}/reports/https-sclient.txt"

if [[ "${1:-}" == "-h" || "${1:-}" == "--help" ]]; then
    sed -n '2,11p' "$0"
    exit 0
fi
if [[ $# -ne 0 ]]; then
    echo "ERROR: verify-https.sh takes no arguments." >&2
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

docker_path() {
    if command -v cygpath >/dev/null 2>&1; then
        cygpath -w "$1"
    else
        printf '%s' "$1"
    fi
}

stop_staging_proxy() {
    say "Stopping pencil2-staging-proxy. Staging volumes are left in place."
    compose --profile edge stop caddy || true
}

require_cmd docker
require_cmd curl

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

: "${PENCIL2_DOMAIN:?PENCIL2_DOMAIN must be set}"
PENCIL2_HTTPS_PORT="${PENCIL2_HTTPS_PORT:-18443}"

if [[ ! "${PENCIL2_DOMAIN}" =~ ^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$ ]]; then
    echo "ERROR: PENCIL2_DOMAIN must be one hostname, with no scheme, port, or path." >&2
    exit 2
fi
if [[ ! "${PENCIL2_HTTPS_PORT}" =~ ^[1-9][0-9]{0,4}$ ]] || [[ "${PENCIL2_HTTPS_PORT}" -gt 65535 ]]; then
    echo "ERROR: PENCIL2_HTTPS_PORT must be a TCP port." >&2
    exit 2
fi

mkdir -p "${WORK}/reports"

compose() {
    env -u COMPOSE_FILE -u COMPOSE_PROJECT_NAME \
        docker compose -p pencil2staging \
        -f "${DEPLOY_DIR}/docker-compose.yml" \
        -f "${DEPLOY_DIR}/docker-compose.staging.yml" \
        --env-file "${ENV_STAGING}" "$@"
}

postgres_ports="$(docker inspect -f '{{json .HostConfig.PortBindings}}' pencil2-staging-postgres 2>/dev/null || true)"
if [[ -n "${postgres_ports}" && "${postgres_ports}" != "{}" && "${postgres_ports}" != "null" ]]; then
    echo "ERROR: staging postgres published host ports: ${postgres_ports}" >&2
    exit 1
fi

server_running="$(docker inspect -f '{{.State.Running}}' pencil2-staging-server 2>/dev/null || true)"
if [[ "${server_running}" != "true" ]]; then
    echo "ERROR: pencil2-staging-server is not running. Run: bash ${SCRIPT_DIR}/verify-staging.sh" >&2
    echo "HTTPS acceptance does not publish Pencil2.Server by itself." >&2
    exit 1
fi

on_edge="$(docker inspect -f '{{json .NetworkSettings.Networks}}' pencil2-staging-server 2>/dev/null || true)"
if [[ "${on_edge}" != *"pencil2_staging_edge"* ]]; then
    echo "ERROR: pencil2-staging-server is not attached to pencil2_staging_edge, so Caddy cannot reach it." >&2
    exit 1
fi

say "Starting staging Caddy on 127.0.0.1:${PENCIL2_HTTPS_PORT} for ${PENCIL2_DOMAIN} (local CA, no DNS change)."
cd "${DEPLOY_DIR}"
compose --profile edge up -d caddy

proxy_running=""
for _ in $(seq 1 30); do
    proxy_running="$(docker inspect -f '{{.State.Running}}' pencil2-staging-proxy 2>/dev/null || true)"
    if [[ "${proxy_running}" == "true" ]]; then
        break
    fi
    sleep 2
done
if [[ "${proxy_running}" != "true" ]]; then
    echo "ERROR: pencil2-staging-proxy did not start." >&2
    compose logs --tail 80 caddy >&2 || true
    exit 1
fi

bindings="$(docker inspect -f '{{range $p, $conf := .HostConfig.PortBindings}}{{$p}}{{range $conf}} {{.HostIp}}:{{.HostPort}}{{end}}{{"\n"}}{{end}}' pencil2-staging-proxy)"
bindings="$(printf '%s\n' "${bindings}" | sed '/^[[:space:]]*$/d')"
expected_binding="443/tcp 127.0.0.1:${PENCIL2_HTTPS_PORT}"
if [[ "${bindings}" != "${expected_binding}" ]]; then
    echo "ERROR: staging Caddy port bindings are not loopback-only ${expected_binding}." >&2
    printf '%s\n' "${bindings}" >&2
    stop_staging_proxy
    exit 1
fi

mounts="$(docker inspect -f '{{range .Mounts}}{{.Source}} -> {{.Destination}}{{"\n"}}{{end}}' pencil2-staging-proxy)"
if ! printf '%s\n' "${mounts}" | grep -E -q 'Caddyfile\.staging -> .*/Caddyfile$'; then
    echo "ERROR: pencil2-staging-proxy is not using Caddyfile.staging." >&2
    printf '%s\n' "${mounts}" >&2
    stop_staging_proxy
    exit 1
fi

rm -f "${CA_FILE}"
ca_ready=0
for _ in $(seq 1 30); do
    if docker cp pencil2-staging-proxy:/data/caddy/pki/authorities/local/root.crt "$(docker_path "${CA_FILE}")" 2>/dev/null; then
        if [[ -s "${CA_FILE}" ]]; then
            ca_ready=1
            break
        fi
    fi
    sleep 2
done
if [[ "${ca_ready}" != "1" ]]; then
    echo "ERROR: Caddy local CA was not written to /data/caddy/pki/authorities/local/root.crt." >&2
    compose logs --tail 80 caddy >&2 || true
    stop_staging_proxy
    exit 1
fi

if docker logs pencil2-staging-proxy 2>&1 | grep -E -i 'letsencrypt|acme-v02' >/dev/null; then
    echo "ERROR: staging Caddy logs mention a public ACME issuer. Stopping the proxy." >&2
    stop_staging_proxy
    exit 1
fi

say "Requesting https://${PENCIL2_DOMAIN}:${PENCIL2_HTTPS_PORT}/healthz via curl --resolve ${PENCIL2_DOMAIN}:${PENCIL2_HTTPS_PORT}:127.0.0.1."
health_body=""
http_code=""
ssl_verify=""
for _ in $(seq 1 30); do
    if curl --silent --show-error --max-time 5 \
        --cacert "${CA_FILE}" \
        --resolve "${PENCIL2_DOMAIN}:${PENCIL2_HTTPS_PORT}:127.0.0.1" \
        --dump-header "${HEADERS}" \
        --output "${BODY}" \
        --write-out '%{http_code} %{ssl_verify_result}\n' \
        "https://${PENCIL2_DOMAIN}:${PENCIL2_HTTPS_PORT}/healthz" > "${WORK}/reports/https-curl-status.txt"; then
        read -r http_code ssl_verify < "${WORK}/reports/https-curl-status.txt"
        health_body="$(cat "${BODY}" 2>/dev/null || true)"
        if [[ "${http_code}" == "200" ]]; then
            break
        fi
    fi
    sleep 2
done

if [[ "${http_code}" != "200" || "${ssl_verify}" != "0" ]]; then
    echo "ERROR: HTTPS health check failed (http=${http_code:-none}, ssl_verify_result=${ssl_verify:-none})." >&2
    cat "${BODY}" >&2 || true
    compose logs --tail 80 caddy >&2 || true
    exit 1
fi

if [[ "${health_body}" != *'"status":"ok"'* && "${health_body}" != *'"status": "ok"'* ]]; then
    echo "ERROR: /healthz through Caddy did not return status ok." >&2
    printf '%s\n' "${health_body}" >&2
    exit 1
fi
if [[ "${health_body}" != *"PostgreSql"* ]]; then
    echo "ERROR: /healthz through Caddy was not provider PostgreSql." >&2
    printf '%s\n' "${health_body}" >&2
    exit 1
fi
if ! grep -E -i -q '^strict-transport-security:' "${HEADERS}"; then
    echo "ERROR: Caddy did not send Strict-Transport-Security. The response may have bypassed the proxy." >&2
    exit 1
fi
if ! grep -E -i -q '^x-content-type-options:[[:space:]]*nosniff' "${HEADERS}"; then
    echo "ERROR: Caddy did not send X-Content-Type-Options: nosniff." >&2
    exit 1
fi

openssl_status="skipped"
if command -v openssl >/dev/null 2>&1; then
    sclient_cmd=(openssl s_client -connect "127.0.0.1:${PENCIL2_HTTPS_PORT}"
        -servername "${PENCIL2_DOMAIN}" -verify_hostname "${PENCIL2_DOMAIN}"
        -CAfile "${CA_FILE}" -verify_return_error)
    if command -v timeout >/dev/null 2>&1; then
        timeout 15 "${sclient_cmd[@]}" </dev/null > "${SCLIENT}" 2>&1 || {
            echo "ERROR: openssl s_client did not verify the staging certificate." >&2
            cat "${SCLIENT}" >&2 || true
            exit 1
        }
    else
        "${sclient_cmd[@]}" </dev/null > "${SCLIENT}" 2>&1 || {
            echo "ERROR: openssl s_client did not verify the staging certificate." >&2
            cat "${SCLIENT}" >&2 || true
            exit 1
        }
    fi
    if ! grep -E -q 'Verify return code: 0|Verification: OK' "${SCLIENT}"; then
        echo "ERROR: openssl did not report a verified staging certificate." >&2
        cat "${SCLIENT}" >&2 || true
        exit 1
    fi
    openssl_status="pass"
fi

cat > "${REPORT}" <<EOF
result=pass
domain=${PENCIL2_DOMAIN}
bind=127.0.0.1:${PENCIL2_HTTPS_PORT}
http_code=${http_code}
ssl_verify_result=${ssl_verify}
provider_marker=PostgreSql
caddy_header=strict-transport-security
openssl=${openssl_status}
ca_file=${CA_FILE}
dns_changes=none
firewall_changes=none
EOF

say "HTTPS acceptance passed for ${PENCIL2_DOMAIN} on 127.0.0.1:${PENCIL2_HTTPS_PORT} (openssl=${openssl_status})."
say "Report: ${REPORT}. Stop the stack with: docker compose -p pencil2staging -f docker-compose.yml -f docker-compose.staging.yml --env-file .env.staging --profile '*' down"
