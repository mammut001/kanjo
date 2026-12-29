# Kanjo Family Usage Server

Self-hosted usage report receiver and web dashboard for Kanjo family/team AI usage tracking. Supports public HTTPS deployment behind Firebase Google Sign-In, intranet shared-token authentication, or read-only trusted LAN mode, with optional Antigravity quota-pool tracking.

> [!TIP]
> For a comprehensive, step-by-step first-time deployment guide (both **Cloudflare Tunnel + Google Sign-In** and **Intranet / Token / Non-Antigravity** setups), see **[DEPLOY.md](DEPLOY.md)** (English & 简体中文).

## Architecture

- **Ingress Modes**:
  - **Cloudflare Tunnel (`NO_TUNNEL=0`, default)** (`https://usage.example.com`):
    - `POST /api/report` and `GET /healthz` → `http://family-app:8788` (report intake API)
    - All other paths for `usage.example.com` → `http://family-app:8787` (web dashboard)
    - Unmatched requests return HTTP 404. Neither port is published on public interfaces (port 8787 can optionally be published to Tailscale via `PUBLISH_TAILSCALE=1`).
  - **Intranet / Direct / Reverse Proxy (`NO_TUNNEL=1`)**:
    - Skips `family-cloudflared` and publishes ports `8787` (dashboard) and `8788` (API) according to `PUBLISH_BIND`, `PUBLISH_TAILSCALE=1`, `PUBLISH_LAN=1` (`0.0.0.0`), or `127.0.0.1` (default when `NO_TUNNEL=1`, for a local TLS reverse proxy such as Caddy, Nginx, or `tailscale serve`).
    - **Private LAN / Tailscale HTTP support**: Kanjo clients (CLI, Linux/Windows installers, macOS app, Windows app) directly allow `http://` for loopback (`localhost`, `127.0.0.0/8`, `::1`), RFC 1918 private IPv4 (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`), Tailscale / CGNAT (`100.64.0.0/10`), IPv6 link-local (`fe80::/10`) & ULA (`fc00::/7`), and intranet hostnames (`*.local`, `*.lan`, `*.internal`, `*.home.arpa`, `*.ts.net`, or bare single-label hostnames like `nas` / `homelab`). Public-internet plaintext `http://` is strictly rejected (HTTPS required). Placing a TLS reverse proxy (`tailscale serve` or Caddy) in front of `:8788` remains optional and recommended on untrusted networks.
- **Dashboard Authentication Modes (`FAMILY_AUTH_MODE`)**:
  - **`google` (default)**: Protected by Firebase Authentication (Google Sign-In) + `FAMILY_ADMIN_EMAILS` allowlist. Uses pure-Python RSASSA-PKCS1-v1_5 SHA-256 JWT verification against Google JWKs, `__Host-family_session` cookie (`Secure; HttpOnly; SameSite=Strict; Max-Age=604800`), HSTS, and strict CSP for Firebase origins.
  - **`token` (intranet shared access token)**: Protected by `FAMILY_DASHBOARD_TOKEN` (single token or comma-separated tokens, verified via `hmac.compare_digest`). No Firebase or Google account needed; `FAMILY_PUBLIC_ORIGIN` is optional. Tightens CSP (`script-src 'self'`) by dropping all Google/Firebase origins. Automatically adapts cookies/HSTS for plain HTTP LAN (`family_session` without `Secure` and no HSTS) vs HTTPS (`__Host-family_session` + HSTS) and falls back to same-host `Origin` / `Sec-Fetch-Site: same-origin` CSRF checks when `FAMILY_PUBLIC_ORIGIN` is unset.
  - **`none` (read-only trusted LAN / VPN)**: Serves `GET /` without login (`GET /login` redirects `302 -> /`; `/auth/*` returns `404`), logs a loud startup warning, and **disables `/settings` (`403`) by default** so viewers cannot modify cycle settings. Admins configure settings via the `settings get/set` CLI, or can opt in with `FAMILY_ALLOW_ANONYMOUS_SETTINGS=1`.
- **Report Ingest Security (`POST /api/report` on `:8788`)**:
  - Unchanged across all dashboard auth modes: strictly requires a per-member `Authorization: Bearer <token>` (stored as SHA-256 hashes), enforces per-device and per-token rate limits, 2 MB limit, and privacy backstop checks (rejects emails, `/Users/`, `/home/`, Windows paths, or forbidden keys).
- **Optional Antigravity Tracking (`FAMILY_ANTIGRAVITY`) & Multi-Agent Quotas**:
  - **`auto` (default)**: Enables the Antigravity quota pool card, `since_reset` range tab, projection insight, and Antigravity favicon only when at least one active (non-merged) member has reported Antigravity data (`quota_windows.antigravity`, `"antigravity"` in `plans`, `antigravity` usage in `by_agent`, or `"antigravity"` in `scope.agents`). Otherwise hides Antigravity-specific UI and uses neutral Kanjo branding (`/static/kanjo-favicon.svg`).
  - **`on`**: Always shows Antigravity quota pool UI, `since_reset`, and Antigravity branding.
  - **`off`**: Always hides Antigravity quota pool UI, `since_reset`, and projection insight; uses neutral Kanjo branding.
  - **Non-Antigravity member quotas & plans**: Member cards automatically display reported non-Antigravity quota windows (`quota_windows`, e.g. Claude Code, Codex CLI, Copilot CLI, Grok, Qwen, etc.) and subscription plan badges (`plans`) alongside the optional Antigravity pool (and whenever Antigravity UI is hidden).
- **Client Onboarding Defaults & Custom 31-Agent Selection**:
  - **New-user default = `all`**: Fresh runs of `scripts/install-family-linux.sh` and `scripts/install-family-windows.ps1` (option `[1]` in interactive mode or non-interactive default when `--agents` / `-Agents` is omitted) and toggling Family Usage OFF → ON in the macOS or Windows desktop app when `family.agents` has never been set automatically persist `all` agents. Existing configs without `family.agents` remain backward-compatible (`antigravity`) and Linux re-runs preserve existing `KANJO_FAMILY_AGENTS`.
  - **All 31 Kanjo agents**: Both macOS and Windows desktop settings provide a custom multi-agent checklist with a compact default view (local detected ∪ configured ∪ core 8 agents) and a **Show all 31 agents / Show fewer agents** toggle covering all 31 Kanjo agents with brand color dots.
- **Storage**:
  - SQLite database at `/opt/family-usage/data/family.db` (inside container: `/data/family.db`) with members, SHA-256 hashed bearer tokens, 7-day server sessions, 90-day daily historical reports, and `settings(key, value)`.

---

## Zero-Google Intranet Quickstart (4 Steps)

No public domain, Cloudflare Tunnel, or Firebase/Google account is needed to run on a home LAN, NAS, or Tailscale network:

1. **Generate `family.env` in one command**:
   ```bash
   cd /opt/family-usage
   python3 -m family_server init --output family.env
   ```
   This atomically creates `family.env` (`0600`) with `FAMILY_AUTH_MODE=token`, `NO_TUNNEL=1`, `FAMILY_ANTIGRAVITY=auto`, and an auto-generated high-entropy `FAMILY_DASHBOARD_TOKEN`. Add `PUBLISH_LAN=1` (or `PUBLISH_TAILSCALE=1`) if exposing directly to your LAN / Tailscale without a local reverse proxy.
2. **Start the server**:
   ```bash
   ./deploy.sh
   # Or run directly without Docker:
   # python3 -m family_server serve --auth-mode token --api-host 0.0.0.0 --dashboard-host 0.0.0.0
   ```
3. **Add members from the web UI (no SSH required)**:
   Open `http://<LAN-IP>:8787`, log in with `FAMILY_DASHBOARD_TOKEN`, go to **设置 (`/settings`) → 成员与上报令牌** to add members, rotate or revoke tokens, and one-click copy each member's one-time token and ready-to-run Mac / Windows / Linux client commands.
4. **Configure clients with your LAN / Tailscale URL**:
   Paste `http://<LAN-IP>:8788` (e.g. `http://192.168.1.10:8788` or `http://100.x.y.z:8788`) and the member token into Kanjo macOS/Windows settings, the install scripts, or `kanjo report-family`. Private LAN / Tailscale HTTP works out of the box; public-internet reporting still requires HTTPS.

---

## Configuration (`/opt/family-usage/family.env`)

Server configuration is read by `deploy.sh` from `/opt/family-usage/family.env` and passed to Docker via `--env-file`.

> [!IMPORTANT]
> - Never commit real admin emails, tokens, or credentials to git. Use placeholders in documentation.
> - **Values in `family.env` are literal (no shell quoting)**: Docker reads `--env-file` literally without shell quote stripping. Do not wrap values in quotes (e.g. write `FIREBASE_WEB_CONFIG_JSON={"apiKey":...}` rather than `'{"apiKey":...}'`).

### Option A: Public Cloudflare Tunnel + Google Sign-In (`FAMILY_AUTH_MODE=google`, default)

```bash
FAMILY_AUTH_MODE=google
FAMILY_ANTIGRAVITY=auto

# Public Origin for CSRF enforcement (required in google mode)
FAMILY_PUBLIC_ORIGIN=https://usage.example.com

# Firebase Project Configuration (compact JSON on a single line, no surrounding quotes)
FIREBASE_PROJECT_ID=your-family-usage
FIREBASE_WEB_CONFIG_JSON={"apiKey":"AIzaSy...","authDomain":"your-project-id.firebaseapp.com","projectId":"your-project-id","appId":"1:...:web:...","messagingSenderId":"..."}

# Allowed Admin Emails (comma-separated, case-insensitive)
FAMILY_ADMIN_EMAILS=admin@example.com,user@example.com

# Server timezone for billing cycle calculations (default: America/Toronto)
FAMILY_TIMEZONE=America/Toronto

# Optional: Set to 1 to publish port 8787 on Tailscale IP
PUBLISH_TAILSCALE=0
```

### Option B: Intranet Shared-Token Auth without Cloudflare Tunnel (`FAMILY_AUTH_MODE=token`)

```bash
NO_TUNNEL=1
FAMILY_AUTH_MODE=token
FAMILY_ANTIGRAVITY=auto

# Single token or comma-separated tokens (recommended >= 16 characters; e.g. openssl rand -hex 24)
FAMILY_DASHBOARD_TOKEN=replace-with-strong-random-token

# Optional: set when behind a fixed reverse proxy origin (omit for direct LAN IP access)
# FAMILY_PUBLIC_ORIGIN=https://usage.lan

# Port publishing when NO_TUNNEL=1:
# - PUBLISH_LAN=1 publishes 0.0.0.0:8787 & 8788
# - PUBLISH_BIND=<ip> publishes <ip>:8787 & 8788
# - PUBLISH_TAILSCALE=1 (with TAILSCALE_IP) publishes <tailscale-ip>:8787 & 8788
# - Omit all three to bind 127.0.0.1:8787 & 8788 for a local TLS reverse proxy
PUBLISH_LAN=1

FAMILY_TIMEZONE=Asia/Shanghai
```

### Option C: Read-Only Trusted LAN (`FAMILY_AUTH_MODE=none`)

```bash
NO_TUNNEL=1
FAMILY_AUTH_MODE=none
FAMILY_ANTIGRAVITY=auto
PUBLISH_LAN=1

# Keep /settings disabled (403) in anonymous mode; configure via CLI `settings set`.
# Set to 1 ONLY on a single-user / fully trusted LAN if you want web /settings writable:
FAMILY_ALLOW_ANONYMOUS_SETTINGS=0
```

---

## Deployment Steps

### 1. Prerequisites (`/opt/family-usage`)

- Docker running on Linux (no `docker-compose` needed).
- For Cloudflare Tunnel (`NO_TUNNEL=0`): Tunnel credentials JSON in `/opt/family-usage/cloudflared/<TUNNEL_ID>.json`.
- Configuration file `/opt/family-usage/family.env` (or environment variables when using `NO_TUNNEL=1`).

### 2. Run Deployment Script

```bash
cd /opt/family-usage
# Cloudflare Tunnel mode (TUNNEL_ID auto-detected from cloudflared/*.json, or exported):
./deploy.sh

# Or intranet non-tunnel mode (when NO_TUNNEL=1 is set in family.env or shell):
NO_TUNNEL=1 ./deploy.sh
```

The script is idempotent. It:
1. Sources `/opt/family-usage/family.env` if present and validates `FAMILY_AUTH_MODE` / `FAMILY_DASHBOARD_TOKEN` / `TUNNEL_ID` (when `NO_TUNNEL=0`).
2. Renders `cloudflared/config.yml` from `cloudflared/config.yml.template` (skipped when `NO_TUNNEL=1`).
3. Creates Docker network `family-net` if missing.
4. Builds the `family-usage-app` image (`python:3.14-slim`, non-root user).
5. Starts `family-app` connected to `family-net` with the configured port bindings and environment variables.
6. Starts `family-cloudflared` (or removes any stale `family-cloudflared` container when `NO_TUNNEL=1`).

### 3. Verify Deployment

```bash
# Public health check (via Cloudflare Tunnel) or local/intranet check
curl -i https://usage.example.com/healthz
# Expected: HTTP 200 {"status":"ok"}

# Unauthenticated access to dashboard:
# - google / token mode: HTTP 302 Found -> /login
# - none mode: HTTP 200 OK (dashboard HTML directly)
curl -i https://usage.example.com/
```

---

## CLI Reference (`python -m family_server`)

Run commands inside the running `family-app` container via `docker exec family-app python -m family_server ...`:

### Initialization (`init`)

Generate a ready-to-use `family.env` (`0600` permissions) without editing templates by hand:

```bash
# Intranet token mode (default: FAMILY_AUTH_MODE=token, NO_TUNNEL=1, FAMILY_ANTIGRAVITY=auto, auto-generated token)
python3 -m family_server init --output /opt/family-usage/family.env

# Optional flags: --auth-mode {token,none,google} --antigravity {auto,on,off}
#                 --public-origin URL --dashboard-token TOKEN --allow-anonymous-settings --force
```

### Server Flags (`serve`)

In addition to environment variables, `python -m family_server serve` accepts:
- `--auth-mode {google,token,none}` (env: `FAMILY_AUTH_MODE`)
- `--dashboard-token TOKEN` (env: `FAMILY_DASHBOARD_TOKEN`)
- `--allow-anonymous-settings` (env: `FAMILY_ALLOW_ANONYMOUS_SETTINGS`)
- `--antigravity {auto,on,off}` (env: `FAMILY_ANTIGRAVITY`)
- `--public-origin URL`, `--admin-emails LIST`, `--firebase-project-id ID`
- `--api-host`, `--api-port`, `--dashboard-host`, `--dashboard-port`, `--db`

### Member & Device Management

```bash
# Add a member (prints the bearer token once)
docker exec family-app python -m family_server member add "Alice"

# List / revoke members
docker exec family-app python -m family_server member list
docker exec family-app python -m family_server member revoke "Bob"

# List / remove a retired computer for a member
docker exec family-app python -m family_server device list --member "Alice"
docker exec family-app python -m family_server device remove --member "Alice" --device <16-hex-id>

# Merge two members (keeps both tokens active under target member)
docker exec family-app python -m family_server member merge --from "Windows VM" --into "Payton Mac"
docker exec family-app python -m family_server member tokens --member "Payton Mac"

# Manual prune (auto-prunes hourly on report intake)
docker exec family-app python -m family_server prune
```

---

## Billing Cycle & Admin Settings

The family manager configures the billing cycle anchor day, optional tracking start date, and timezone via `/settings` (in `google` or `token` mode) or via the CLI (in any mode, including read-only `none` mode).

### Web Settings (`/settings`)

- **Routes**:
  - `GET /settings`: Available in `google` (requires allowlisted session) and `token` (requires valid token session) modes; returns `403 Forbidden` in `none` mode unless `FAMILY_ALLOW_ANONYMOUS_SETTINGS=1`.
  - `POST /settings`: Validates inputs and CSRF origin, saves cycle/timezone settings to SQLite `settings`, and redirects to `/settings?saved=1` (changes logged without PII).
  - **成员与上报令牌 (`POST /settings/members/add`, `/rotate`, `/revoke`)**: Add members, rotate tokens, or revoke members directly from `/settings` (same admin auth + CSRF checks). Newly created or rotated tokens are rendered once (`Cache-Control: no-store`, never in URLs or logs) with one-click copy buttons for the token and ready-to-run client commands.
- **Configurable Settings**:
  - `cycle_anchor_day`: Billing cycle anchor day (1–31). Shorter months clamp to the last day of the month (e.g. Feb 28/29, Apr 30). Defaults to calendar month (1) if unset.
  - `tracking_start`: Optional `YYYY-MM-DD` start date. Reports before this date are excluded everywhere on the dashboard. Exception: once the date is more than about two months ago, "All" counts its month as a whole and says so, because reports only carry two months of daily numbers.
  - `timezone`: IANA timezone name (e.g. `America/Toronto`, `Asia/Shanghai`). Defaults to `FAMILY_TIMEZONE` or `America/Toronto`.

### CLI Settings (`settings get` / `settings set`)

Ideal for `FAMILY_AUTH_MODE=none` (read-only dashboard) or automated provisioning:

```bash
# Inspect current settings
docker exec family-app python -m family_server settings get

# Update cycle anchor day, tracking start date, and timezone
docker exec family-app python -m family_server settings set \
  --cycle-anchor-day 15 \
  --tracking-start 2026-11-01 \
  --timezone Asia/Shanghai

# Clear tracking_start
docker exec family-app python -m family_server settings set --clear-tracking-start
```

---

## Database Backup

SQLite supports online non-blocking backups via `.backup`:

```bash
sqlite3 /opt/family-usage/data/family.db ".backup '/opt/family-usage/data/family-backup-$(date +%Y%m%d%H%M%S).db'"
```

Automated daily backup cron (`crontab -e`):

```cron
# Daily backup of Kanjo family usage database at 03:00 UTC
0 3 * * * mkdir -p /opt/family-usage/backups && /usr/bin/sqlite3 /opt/family-usage/data/family.db ".backup '/opt/family-usage/backups/family-\$(date +\%Y\%m\%d).db'" && find /opt/family-usage/backups -name "family-*.db" -mtime +30 -delete
```

When running directly on a host without Docker, both listeners bind to `127.0.0.1` by default. Set `FAMILY_API_HOST` and `FAMILY_DASHBOARD_HOST` explicitly to expose them.
