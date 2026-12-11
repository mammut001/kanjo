#!/usr/bin/env bash
set -euo pipefail

# Kanjo family usage deployment script
# Designed to run idempotently on a VPS or intranet host (default: /opt/family-usage)

DEPLOY_DIR="${FAMILY_DEPLOY_DIR:-/opt/family-usage}"
if [ -d "${DEPLOY_DIR}" ]; then
  cd "${DEPLOY_DIR}"
fi

BASE_DIR="$(pwd)"
DATA_DIR="${DEPLOY_DIR}/data"
if [ ! -d "${DEPLOY_DIR}" ]; then
  DATA_DIR="${BASE_DIR}/data"
fi

CLOUDFLARED_DIR="${DEPLOY_DIR}/cloudflared"
if [ ! -d "${DEPLOY_DIR}" ]; then
  CLOUDFLARED_DIR="${BASE_DIR}/cloudflared"
fi

# Load environment configuration from family.env if present
ENV_FILE="${DEPLOY_DIR}/family.env"
if [ ! -f "${ENV_FILE}" ] && [ -f "${BASE_DIR}/family.env" ]; then
  ENV_FILE="${BASE_DIR}/family.env"
fi

if [ -f "${ENV_FILE}" ]; then
  echo "✓ Sourcing configuration from ${ENV_FILE}"
  set -a
  # shellcheck source=/dev/null
  . "${ENV_FILE}"
  set +a
else
  echo "Note: ${ENV_FILE} not found; proceeding with environment defaults"
fi

FAMILY_AUTH_MODE="${FAMILY_AUTH_MODE:-google}"
FAMILY_ANTIGRAVITY="${FAMILY_ANTIGRAVITY:-auto}"
FAMILY_ALLOW_ANONYMOUS_SETTINGS="${FAMILY_ALLOW_ANONYMOUS_SETTINGS:-0}"
FAMILY_API_PORT="${FAMILY_API_PORT:-8788}"
FAMILY_DASHBOARD_PORT="${FAMILY_DASHBOARD_PORT:-8787}"

NO_TUNNEL="${NO_TUNNEL:-0}"
TAILSCALE_IP="${TAILSCALE_IP:-}"
PUBLISH_TAILSCALE="${PUBLISH_TAILSCALE:-0}"
PUBLISH_LAN="${PUBLISH_LAN:-0}"
PUBLISH_BIND="${PUBLISH_BIND:-}"

case "${FAMILY_AUTH_MODE}" in
  google|token|none) ;;
  *)
    echo "Error: FAMILY_AUTH_MODE must be one of 'google', 'token', or 'none' (got: ${FAMILY_AUTH_MODE})" >&2
    exit 1
    ;;
esac

if [ "${FAMILY_AUTH_MODE}" = "token" ] && [ -z "${FAMILY_DASHBOARD_TOKEN:-}" ]; then
  echo "Error: FAMILY_DASHBOARD_TOKEN must be set when FAMILY_AUTH_MODE=token" >&2
  exit 1
fi

if [ "${PUBLISH_TAILSCALE}" = "1" ] && [ -z "${TAILSCALE_IP}" ]; then
  echo "Error: TAILSCALE_IP environment variable must be set when PUBLISH_TAILSCALE=1" >&2
  exit 1
fi

# Determine TUNNEL_ID from env or credentials file (unless NO_TUNNEL=1)
if [ "${NO_TUNNEL}" != "1" ]; then
  if [ -z "${TUNNEL_ID:-}" ]; then
    CRED_FILE=$(ls -1 "${CLOUDFLARED_DIR}"/*.json 2>/dev/null | head -n 1 || true)
    if [ -n "${CRED_FILE}" ]; then
      TUNNEL_ID=$(basename "${CRED_FILE}" .json)
      echo "Detected TUNNEL_ID from credentials file: ${TUNNEL_ID}"
    else
      echo "Error: TUNNEL_ID environment variable is required (or credentials JSON in cloudflared/, or set NO_TUNNEL=1 for intranet/non-tunnel mode)" >&2
      exit 1
    fi
  fi
fi

echo "=== Deploying Kanjo Family Usage Server ==="
echo "Working directory:    ${BASE_DIR}"
echo "Auth mode:            ${FAMILY_AUTH_MODE}"
echo "Antigravity mode:     ${FAMILY_ANTIGRAVITY}"
if [ "${FAMILY_AUTH_MODE}" = "none" ]; then
  echo "Anonymous settings:   ${FAMILY_ALLOW_ANONYMOUS_SETTINGS}"
fi
if [ "${PUBLISH_TAILSCALE}" = "1" ]; then
  echo "Tailscale IP:         ${TAILSCALE_IP}"
fi
echo "Publish Tailscale:    ${PUBLISH_TAILSCALE}"
if [ "${NO_TUNNEL}" = "1" ]; then
  echo "Cloudflare Tunnel:    disabled (NO_TUNNEL=1)"
else
  echo "Cloudflare Tunnel:    enabled (${TUNNEL_ID})"
fi

# 1. Render cloudflared/config.yml from template when Cloudflare Tunnel is enabled
if [ "${NO_TUNNEL}" != "1" ]; then
  if [ -f "cloudflared/config.yml.template" ]; then
    FAMILY_HOSTNAME="${FAMILY_HOSTNAME:-}"
    if [ -z "${FAMILY_HOSTNAME}" ] && [ -n "${FAMILY_PUBLIC_ORIGIN:-}" ]; then
      FAMILY_HOSTNAME=$(echo "${FAMILY_PUBLIC_ORIGIN}" | sed -E 's|^https?://||' | sed -E 's|/.*$||')
    fi
    if [ -n "${FAMILY_HOSTNAME}" ]; then
      sed -e "s/TUNNEL_ID/${TUNNEL_ID}/g" -e "s/YOUR_DOMAIN/${FAMILY_HOSTNAME}/g" cloudflared/config.yml.template > cloudflared/config.yml
    else
      sed "s/TUNNEL_ID/${TUNNEL_ID}/g" cloudflared/config.yml.template > cloudflared/config.yml
    fi
    echo "✓ Rendered cloudflared/config.yml"
  else
    echo "Error: cloudflared/config.yml.template not found (or set NO_TUNNEL=1 to skip Cloudflare Tunnel)" >&2
    exit 1
  fi
fi

# 2. Ensure docker network exists
if ! docker network inspect family-net >/dev/null 2>&1; then
  docker network create family-net
  echo "✓ Created docker network family-net"
else
  echo "✓ Docker network family-net exists"
fi

# 3. Ensure data directory exists
mkdir -p "${DATA_DIR}"

# 4. Build application container image
echo "Building application image family-usage-app..."
docker build -t family-usage-app .
echo "✓ Built image family-usage-app"

# 5. Run/replace family-app container
# With Cloudflare Tunnel (NO_TUNNEL=0): neither port is published on a public interface.
#   Port 8788 is accessible only by cloudflared over family-net.
#   Port 8787 is published to Tailscale IP ONLY if PUBLISH_TAILSCALE=1.
# Without Cloudflare Tunnel (NO_TUNNEL=1): publish API + dashboard ports according to
#   PUBLISH_BIND, PUBLISH_TAILSCALE=1, PUBLISH_LAN=1, or 127.0.0.1 (for local reverse proxy).
PORT_PUBLISH_ARGS=()
if [ "${NO_TUNNEL}" = "1" ]; then
  if [ -n "${PUBLISH_BIND}" ]; then
    PORT_PUBLISH_ARGS+=("-p" "${PUBLISH_BIND}:${FAMILY_DASHBOARD_PORT}:${FAMILY_DASHBOARD_PORT}")
    PORT_PUBLISH_ARGS+=("-p" "${PUBLISH_BIND}:${FAMILY_API_PORT}:${FAMILY_API_PORT}")
    echo "Publishing dashboard (${FAMILY_DASHBOARD_PORT}) and API (${FAMILY_API_PORT}) on ${PUBLISH_BIND}"
  elif [ "${PUBLISH_TAILSCALE}" = "1" ]; then
    PORT_PUBLISH_ARGS+=("-p" "${TAILSCALE_IP}:${FAMILY_DASHBOARD_PORT}:${FAMILY_DASHBOARD_PORT}")
    PORT_PUBLISH_ARGS+=("-p" "${TAILSCALE_IP}:${FAMILY_API_PORT}:${FAMILY_API_PORT}")
    echo "Publishing dashboard (${FAMILY_DASHBOARD_PORT}) and API (${FAMILY_API_PORT}) on Tailscale IP ${TAILSCALE_IP}"
  elif [ "${PUBLISH_LAN}" = "1" ]; then
    PORT_PUBLISH_ARGS+=("-p" "0.0.0.0:${FAMILY_DASHBOARD_PORT}:${FAMILY_DASHBOARD_PORT}")
    PORT_PUBLISH_ARGS+=("-p" "0.0.0.0:${FAMILY_API_PORT}:${FAMILY_API_PORT}")
    echo "Publishing dashboard (${FAMILY_DASHBOARD_PORT}) and API (${FAMILY_API_PORT}) on all interfaces (0.0.0.0)"
  else
    PORT_PUBLISH_ARGS+=("-p" "127.0.0.1:${FAMILY_DASHBOARD_PORT}:${FAMILY_DASHBOARD_PORT}")
    PORT_PUBLISH_ARGS+=("-p" "127.0.0.1:${FAMILY_API_PORT}:${FAMILY_API_PORT}")
    echo "Publishing dashboard (${FAMILY_DASHBOARD_PORT}) and API (${FAMILY_API_PORT}) on 127.0.0.1 (reverse proxy mode)"
  fi
else
  if [ "${PUBLISH_TAILSCALE}" = "1" ]; then
    PORT_PUBLISH_ARGS+=("-p" "${TAILSCALE_IP}:${FAMILY_DASHBOARD_PORT}:${FAMILY_DASHBOARD_PORT}")
    echo "Publishing dashboard port on Tailscale IP ${TAILSCALE_IP}:${FAMILY_DASHBOARD_PORT} (opt-in)"
  else
    echo "Dashboard port ${FAMILY_DASHBOARD_PORT} is not published to host (accessible via cloudflared on family-net)"
  fi
fi

ENV_ARGS=()
if [ -f "${ENV_FILE}" ]; then
  ENV_ARGS+=("--env-file" "${ENV_FILE}")
else
  # Forward explicit environment configuration when family.env is not used.
  # Use -e VAR (without =value) so secrets are not exposed in process arguments.
  for var_name in \
    FAMILY_AUTH_MODE \
    FAMILY_DASHBOARD_TOKEN \
    FAMILY_ANTIGRAVITY \
    FAMILY_ALLOW_ANONYMOUS_SETTINGS \
    FAMILY_PUBLIC_ORIGIN \
    FAMILY_TIMEZONE \
    FAMILY_ADMIN_EMAILS \
    FIREBASE_PROJECT_ID \
    FIREBASE_WEB_CONFIG_JSON \
    FAMILY_API_PORT \
    FAMILY_DASHBOARD_PORT \
    FAMILY_DB; do
    if [ -n "${!var_name:-}" ]; then
      ENV_ARGS+=("-e" "${var_name}")
    fi
  done
fi

echo "Starting container family-app..."
docker rm -f family-app 2>/dev/null || true
docker run -d \
  --name family-app \
  --network family-net \
  --restart unless-stopped \
  -v "${DATA_DIR}:/data" \
  ${PORT_PUBLISH_ARGS[@]+"${PORT_PUBLISH_ARGS[@]}"} \
  ${ENV_ARGS[@]+"${ENV_ARGS[@]}"} \
  family-usage-app
echo "✓ Container family-app is running"

# 6. Run/replace family-cloudflared container (or clean up stale tunnel if NO_TUNNEL=1)
if [ "${NO_TUNNEL}" = "1" ]; then
  docker rm -f family-cloudflared 2>/dev/null || true
  echo "✓ Skipped family-cloudflared (NO_TUNNEL=1)"
else
  echo "Starting container family-cloudflared..."
  docker rm -f family-cloudflared 2>/dev/null || true
  docker run -d \
    --name family-cloudflared \
    --network family-net \
    --restart unless-stopped \
    -v "${CLOUDFLARED_DIR}:/home/nonroot/.cloudflared:ro" \
    -v "${CLOUDFLARED_DIR}/config.yml:/etc/cloudflared/config.yml:ro" \
    cloudflare/cloudflared:2026.10.7 \
    tunnel --no-autoupdate --config /etc/cloudflared/config.yml run
  echo "✓ Container family-cloudflared is running"
fi

echo "=== Deployment complete successfully ==="
