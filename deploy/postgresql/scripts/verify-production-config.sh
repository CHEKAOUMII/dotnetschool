#!/usr/bin/env bash
# Local fail-closed preflight for operator-owned production inputs. It does not
# contact a host, registry, database, Docker daemon, or any external service.

set -euo pipefail
umask 077

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
ENV_FILE="${1:-${PENCIL2_DEPLOY_ENV_FILE:-${DEPLOY_DIR}/.env}}"

if [[ ! -f "${ENV_FILE}" || ! -r "${ENV_FILE}" ]]; then
    echo "ERROR: production environment file is missing or unreadable: ${ENV_FILE}" >&2
    exit 1
fi

set -a
# shellcheck disable=SC1090
source "${ENV_FILE}"
set +a

if [[ "${STAGING_SYNTHETIC_ONLY:-}" == "1" ]]; then
    echo "ERROR: verify-production-config.sh refuses a synthetic staging environment." >&2
    exit 1
fi
if [[ ! "${PENCIL2_SERVER_IMAGE:-}" =~ @sha256:[[:xdigit:]]{64}$ ]]; then
    echo "ERROR: PENCIL2_SERVER_IMAGE must be a real name@sha256:<64-hex> image reference." >&2
    exit 1
fi
if ! python3 - "${PENCIL2_TRUSTED_PROXY_NETWORKS:-}" <<'PY'
import ipaddress
import sys

try:
    network = ipaddress.ip_network(sys.argv[1])
except ValueError:
    raise SystemExit(1)
raise SystemExit(network.prefixlen == 0)
PY
then
    echo "ERROR: PENCIL2_TRUSTED_PROXY_NETWORKS must be the restricted pencil2_edge CIDR." >&2
    exit 1
fi
if ! key_bytes="$(printf '%s' "${PENCIL2_CORRECTION_SIGNING_KEY:-}" | base64 --decode | wc -c)" \
    || [[ "${key_bytes}" -ne 32 ]]; then
    echo "ERROR: PENCIL2_CORRECTION_SIGNING_KEY must encode 32 random bytes in base64." >&2
    exit 1
fi
case "${MOROCCO_SYNC_MODE:-}" in
    oci)
        : "${OCI_CASABLANCA_NAMESPACE:?OCI_CASABLANCA_NAMESPACE must be set}"
        : "${OCI_CASABLANCA_BUCKET:?OCI_CASABLANCA_BUCKET must be set}"
        ;;
    lan_mirror)
        : "${SCHOOL_MIRROR_TARGET:?SCHOOL_MIRROR_TARGET must be set}"
        ;;
    *)
        echo "ERROR: production MOROCCO_SYNC_MODE must be oci or lan_mirror." >&2
        exit 1
        ;;
esac
if [[ -n "${AGE_IDENTITY_FILE:-}" ]]; then
    echo "ERROR: AGE_IDENTITY_FILE must not be stored in the production environment file." >&2
    exit 1
fi
row_floor='[a-z_][a-z0-9_]*:(0|[1-9][0-9]*)'
if [[ ! "${RESTORE_ROW_MINIMUMS:-}" =~ ^${row_floor}(,${row_floor})*$ ]]; then
    echo "ERROR: RESTORE_ROW_MINIMUMS must contain reviewed core-table row floors in table:minimum form." >&2
    exit 1
fi

# Single-school deploy does not require the multi-school overlay. When the
# operator opts in, check references and client-version compatibility without
# contacting a registry, database, or host, and without printing secret values.
case "${MULTISCHOOL_ENABLED:-false}" in
    true)
        python3 "${SCRIPT_DIR}/verify-multischool-release-config.py" "${ENV_FILE}"
        ;;
    false)
        ;;
    *)
        echo "ERROR: MULTISCHOOL_ENABLED must be true or false." >&2
        exit 1
        ;;
esac

echo "PASS: production configuration meets local preflight requirements."
