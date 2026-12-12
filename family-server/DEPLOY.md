# Deploying Kanjo Family Usage Server / 部署 Kanjo 家庭用量服务器

[English](#english) | [简体中文](#简体中文)

---

<a name="english"></a>
# English

This guide walks you through deploying your own Kanjo Family Usage Server using Docker. Choose between two deployment paths:

- **Path A (Public Internet, Default)**: Linux VPS + Cloudflare Tunnel + Firebase Google Sign-In (`FAMILY_AUTH_MODE=google`).
- **Path B (Intranet / LAN / Tailscale, No Domain Needed)**: Self-hosted on an intranet server or NAS with `NO_TUNNEL=1` and either shared access-token login (`FAMILY_AUTH_MODE=token`) or read-only trusted LAN mode (`FAMILY_AUTH_MODE=none`).

The family usage server aggregates high-level token counts and quota windows from all family or team members. By default (`FAMILY_ANTIGRAVITY=auto`), it automatically displays the Google AI Ultra quota pool when members report Antigravity data, and switches to neutral Kanjo branding when members only report other agents (such as Claude Code, Codex, or Cursor).

---

## 1. Prerequisites

### Path A: Public VPS + Cloudflare Tunnel + Google Sign-In (`google` mode)

1. **A Linux VPS with Docker installed** (e.g. Ubuntu 22.04 or 24.04). Standard `docker` is sufficient (no `docker compose` needed).
2. **A domain managed on Cloudflare** (e.g. `example.com`), where you can route a subdomain like `usage.example.com`.
3. **A Google Firebase Project**:
   - Go to the [Firebase Console](https://console.firebase.google.com/) and create a new project.
   - Under **Build → Authentication**, click **Get Started**, enable the **Google** sign-in provider, and save.
   - In **Authentication → Settings → Authorized domains**, add your public domain (e.g. `usage.example.com`).
   - Under **Project Settings (General) → Your apps**, click the web icon (`</>`) to register a web app. Copy the Firebase SDK configuration object:
     ```json
     {
       "apiKey": "AIzaSy...",
       "authDomain": "your-project-id.firebaseapp.com",
       "projectId": "your-project-id",
       "appId": "1:...:web:...",
       "messagingSenderId": "..."
     }
     ```

### Path B: Intranet / Tailscale (`token` or `none` mode — Zero Google / Zero Cloudflare)

1. **Any Linux host or NAS with Docker (or Python 3.9+) installed**.
2. **No domain, Cloudflare account, or Firebase project is required**.
3. **Direct private LAN / Tailscale HTTP works out of the box**: Kanjo clients (CLI, macOS app, Windows app, Linux/Windows install scripts) directly accept `http://` for private LAN IPv4 (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`), Tailscale (`100.64.0.0/10`), IPv6 link-local/ULA, and intranet hostnames (`*.local`, `*.lan`, `*.internal`, `*.home.arpa`, `*.ts.net`, or bare single-label names like `nas`). Public-internet plaintext `http://` is still strictly blocked. (You may optionally add `tailscale serve` or Caddy `tls internal` in front of `:8788` and `:8787` if you want TLS inside the LAN.)

#### 4-Step Intranet Quickstart

1. **Initialize `family.env`** (auto-generates a strong `FAMILY_DASHBOARD_TOKEN` with `FAMILY_AUTH_MODE=token`, `NO_TUNNEL=1`, `FAMILY_ANTIGRAVITY=auto`):
   ```bash
   cd /opt/family-usage
   python3 -m family_server init --output family.env
   # For direct LAN access without a local reverse proxy, append:
   echo 'PUBLISH_LAN=1' >> family.env
   ```
2. **Start the server**:
   ```bash
   ./deploy.sh
   # Or without Docker:
   # python3 -m family_server serve --auth-mode token --api-host 0.0.0.0 --dashboard-host 0.0.0.0
   ```
3. **Open the web UI & add members (no SSH needed)**:
   Open `http://<LAN-IP>:8787`, sign in with the generated `FAMILY_DASHBOARD_TOKEN`, then open **设置 (`/settings`) → 成员与上报令牌** to add members, rotate/revoke tokens, and one-click copy the one-time token and client onboarding commands.
4. **Paste `http://<LAN-IP>:8788` in clients**:
   Enter `http://<LAN-IP>:8788` (e.g. `http://192.168.1.10:8788`) and the member token in Kanjo macOS/Windows settings, the install scripts, or `kanjo report-family`.

---

## 2. Tunnel / Network Setup

### Path A: Cloudflare Tunnel Setup

Cloudflare Tunnel exposes the server container securely without opening incoming ports on your VPS firewall.

1. **Install `cloudflared` locally or on your VPS**:
   ```bash
   cloudflared tunnel login
   ```
2. **Create the tunnel**:
   ```bash
   cloudflared tunnel create family-usage
   ```
   This generates a tunnel UUID (e.g. `12345678-abcd-1234-abcd-1234567890ab`) and saves a credentials JSON file in `~/.cloudflared/<TUNNEL_ID>.json`.
3. **Route DNS to the tunnel**:
   ```bash
   cloudflared tunnel route dns family-usage usage.example.com
   ```
4. **Place credentials in `cloudflared/`**:
   Copy `<TUNNEL_ID>.json` into `/opt/family-usage/cloudflared/`.
   `deploy.sh` renders `cloudflared/config.yml` from `cloudflared/config.yml.template`:
   - `POST /api/report` and `GET /healthz` → `http://family-app:8788`
   - All other routes for your domain → `http://family-app:8787`
   - Unmatched requests → HTTP 404

### Path B: Intranet without Cloudflare Tunnel (`NO_TUNNEL=1`)

Set `NO_TUNNEL=1` in `family.env`. `deploy.sh` skips `cloudflared` and publishes ports `8787` (dashboard) and `8788` (report API) according to:
- **Behind a local TLS reverse proxy (recommended)**: Leave `PUBLISH_LAN`, `PUBLISH_BIND`, and `PUBLISH_TAILSCALE` unset. `deploy.sh` binds `127.0.0.1:8787` and `127.0.0.1:8788`. Example Caddyfile:
  ```caddyfile
  usage.lan {
      tls internal
      handle /api/report {
          reverse_proxy 127.0.0.1:8788
      }
      handle /healthz {
          reverse_proxy 127.0.0.1:8788
      }
      handle {
          reverse_proxy 127.0.0.1:8787
      }
  }
  ```
  Or with Tailscale Serve (provides automatic `https://<machine>.ts.net` TLS):
  ```bash
  tailscale serve --bg --set-path /api/report http://127.0.0.1:8788/api/report
  tailscale serve --bg --set-path /healthz http://127.0.0.1:8788/healthz
  tailscale serve --bg http://127.0.0.1:8787
  ```
- **Direct Tailscale IP binding**: Set `PUBLISH_TAILSCALE=1` and `TAILSCALE_IP=100.x.y.z`.
- **Direct LAN binding**: Set `PUBLISH_LAN=1` (binds `0.0.0.0:8787` and `0.0.0.0:8788`) or `PUBLISH_BIND=192.168.1.50`.
  - When accessing `token` mode over plain `http://192.168.1.50:8787`, the server automatically uses a non-`__Host-`, non-`Secure` session cookie (`family_session`), omits HSTS, and checks same-host `Origin` / `Sec-Fetch-Site` for CSRF so LAN browsers can log in seamlessly.

---

## 3. Environment Configuration (`family.env`)

Create `/opt/family-usage/family.env` on your server.

> [!IMPORTANT]
> **Values in `family.env` are literal (no shell quotes)**: Docker reads `--env-file` literally without stripping quotes. Do **not** wrap strings or JSON in quotes (e.g. write `FAMILY_PUBLIC_ORIGIN=https://usage.example.com` and `FIREBASE_WEB_CONFIG_JSON={"apiKey":...}` rather than `'{"apiKey":...}'`).

### Template A: Public Cloudflare Tunnel + Google Sign-In (`FAMILY_AUTH_MODE=google`)

```bash
# Auth mode: google (default), token, or none
FAMILY_AUTH_MODE=google

# Antigravity quota/pool display: auto (default), on, or off
FAMILY_ANTIGRAVITY=auto

# Public URL of the family server (required in google mode)
FAMILY_PUBLIC_ORIGIN=https://usage.example.com

# Firebase Web App JSON configuration (compact JSON on a single line, NO surrounding quotes)
FIREBASE_WEB_CONFIG_JSON={"apiKey":"AIzaSy...","authDomain":"your-project-id.firebaseapp.com","projectId":"your-project-id","appId":"1:...:web:...","messagingSenderId":"..."}

# Allowed Administrator Google Accounts (comma-separated, case-insensitive)
FAMILY_ADMIN_EMAILS=admin@example.com

# Cloudflare Tunnel ID (matches the filename in cloudflared/<TUNNEL_ID>.json)
TUNNEL_ID=12345678-abcd-1234-abcd-1234567890ab

# Optional: Timezone for cycle aggregation (default: America/Toronto)
FAMILY_TIMEZONE=America/Toronto

# Optional: Set to 1 to also bind dashboard port 8787 to TAILSCALE_IP
PUBLISH_TAILSCALE=0
# TAILSCALE_IP=100.x.y.z
```

### Template B: Intranet Shared-Token Auth (`FAMILY_AUTH_MODE=token`)

```bash
NO_TUNNEL=1
FAMILY_AUTH_MODE=token
FAMILY_ANTIGRAVITY=auto

# Single dashboard token or comma-separated tokens (recommended >= 16 chars)
# Generate with: openssl rand -hex 24
FAMILY_DASHBOARD_TOKEN=replace-with-strong-random-token

# Optional: set if behind a fixed HTTPS proxy URL; omit for direct LAN IP access
# FAMILY_PUBLIC_ORIGIN=https://usage.lan

# Optional: bind 127.0.0.1 by default (for Caddy/Nginx/Tailscale Serve),
# or set PUBLISH_LAN=1 / PUBLISH_BIND=192.168.x.x / PUBLISH_TAILSCALE=1
PUBLISH_LAN=1

FAMILY_TIMEZONE=Asia/Shanghai
```

### Template C: Read-Only Trusted LAN (`FAMILY_AUTH_MODE=none`)

```bash
NO_TUNNEL=1
FAMILY_AUTH_MODE=none
FAMILY_ANTIGRAVITY=auto
PUBLISH_LAN=1

# /settings is disabled (403) by default in none mode; configure via CLI `settings set`.
# Set to 1 ONLY if everyone on the network is trusted to edit cycle settings:
FAMILY_ALLOW_ANONYMOUS_SETTINGS=0
```

### Antigravity Display Options (`FAMILY_ANTIGRAVITY`)

- **`auto` (default)**: Shows the Antigravity quota pool card, `since_reset` range tab, projection insight, and Antigravity favicon only when at least one active member reports Antigravity data (`quota_windows.antigravity`, `"antigravity"` in `plans` / `by_agent` / `scope.agents`). Otherwise hides them and uses neutral Kanjo branding (`/static/kanjo-favicon.svg`).
- **`on`**: Always shows Antigravity pool UI, `since_reset`, and Antigravity branding.
- **`off`**: Always hides Antigravity pool UI, `since_reset`, and projection insight; always uses neutral Kanjo branding.

---

## 4. Deploy and Verify

1. **Copy the server directory to your host**:
   ```bash
   # From your local repository:
   rsync -avz family-server/ user@your-host:/opt/family-usage/
   ```
2. **Run deployment script**:
   ```bash
   cd /opt/family-usage
   bash deploy.sh
   ```
   `deploy.sh` creates Docker network `family-net`, builds `family-usage-app`, starts `family-app`, and starts `family-cloudflared` (unless `NO_TUNNEL=1`).
3. **Verify the server is healthy**:
   ```bash
   curl -i https://usage.example.com/healthz
   # Or in intranet direct mode:
   curl -i http://127.0.0.1:8788/healthz
   # Expected response: HTTP 200 {"status":"ok"}
   ```
4. **Access the dashboard**:
   - **`google` mode**: Open `https://usage.example.com/` and sign in with an allowlisted Google account in `FAMILY_ADMIN_EMAILS`.
   - **`token` mode**: Open your dashboard URL and enter one of the tokens from `FAMILY_DASHBOARD_TOKEN`.
   - **`none` mode**: Open the dashboard URL directly (read-only). Configure billing cycle settings via CLI:
     ```bash
     docker exec family-app python -m family_server settings get
     docker exec family-app python -m family_server settings set --cycle-anchor-day 15 --timezone Asia/Shanghai
     ```

---

## 5. Member Management & Client Onboarding

Member tokens are generated on the server and stored as SHA-256 hashes in SQLite. Even in `token` or `none` dashboard modes, `POST /api/report` always requires a per-member Bearer token.

### Adding / managing members

- **Recommended (Web UI — no SSH needed)**: Open **设置 (`/settings`) → 成员与上报令牌** in your browser (`google` or `token` mode) to add members, rotate or revoke tokens, and one-click copy each member's one-time token and ready-to-run client commands.
- **Alternative (CLI)**:

```bash
# Add a member (prints the bearer token once)
docker exec family-app python -m family_server member add "Alice"

# Revoke a member
docker exec family-app python -m family_server member revoke "Alice"

# List / remove a retired computer
docker exec family-app python -m family_server device list --member "Alice"
docker exec family-app python -m family_server device remove --member "Alice" --device <DEVICE_ID>

# Merge two members into one
docker exec family-app python -m family_server member merge --from "Windows VM" --into "Payton Mac"
docker exec family-app python -m family_server member tokens --member "Payton Mac"
```

### What to send to a family or team member

Send the member:
1. The **server address**: `https://usage.example.com` (public HTTPS) or `http://<LAN-IP>:8788` (e.g. `http://192.168.1.10:8788` / `http://100.x.y.z:8788` on private LAN or Tailscale; public-internet `http://` is blocked)
2. Their **personal token** (e.g. `kanjo_fam_...`)
3. Setup instructions for their computer (and optionally which agent scope to report; fresh installs default to `all`):
   - `all` — All agents (default for new installs)
   - `all,-antigravity` — All agents except Antigravity (e.g. Claude Code, Codex, Cursor, Gemini CLI, etc.)
   - `antigravity` — Antigravity only

- **Mac / Windows Desktop App users**:
  1. Open Kanjo → Settings → **Family usage**.
  2. Toggle it **On** and select **Join a family**.
  3. Paste Server URL (`https://usage.example.com` or LAN `http://192.168.1.10:8788`) and your token (stored securely in macOS Keychain / Windows Credential Manager).
  4. Optionally enter your display name (e.g. `Alice (MacBook)`), and choose your **Agent scope** (`All agents`, `All agents except Antigravity`, `Antigravity only`, or `Custom selection…`).
  5. Click **Report now** to confirm.

- **Windows PowerShell script users**:
  Open PowerShell (as regular user, no administrator rights needed) and run:
  ```powershell
  powershell -ExecutionPolicy Bypass -NoProfile -Command '$f=Join-Path $env:TEMP kanjo-family.ps1; irm https://github.com/mammut001/kanjo/releases/latest/download/install-family-windows.ps1 -OutFile $f; & $f -Server https://usage.example.com'
  # Or on a private LAN / Tailscale network:
  powershell -ExecutionPolicy Bypass -NoProfile -Command '$f=Join-Path $env:TEMP kanjo-family.ps1; irm https://github.com/mammut001/kanjo/releases/latest/download/install-family-windows.ps1 -OutFile $f; & $f -Server http://192.168.1.10:8788'
  ```
  To pre-select agent scope (for example excluding Antigravity), pass `-Agents "all,-antigravity"` (or `-Agents "all"`):
  ```powershell
  ... & $f -Server https://usage.example.com -Agents "all,-antigravity"
  ```
  Paste the token when prompted. The installer schedules a background task running every 30 minutes.

- **Linux / CLI users**:
  ```bash
  bash <(curl -fsSL https://raw.githubusercontent.com/mammut001/kanjo/main/scripts/install-family-linux.sh) --server https://usage.example.com --agents all,-antigravity
  # Or on a private LAN / Tailscale network:
  bash <(curl -fsSL https://raw.githubusercontent.com/mammut001/kanjo/main/scripts/install-family-linux.sh) --server http://192.168.1.10:8788
  ```
  Or run `kanjo report-family --url http://192.168.1.10:8788 --agents all` directly with `KANJO_FAMILY_TOKEN` set.

*(Note: As the family manager, you can also report your own Mac's usage by setting the mode to "Join a family" in Kanjo settings!)*

---

## 6. Security Recommendations

1. **Public deployment (`FAMILY_AUTH_MODE=google`)**:
   - In Google Cloud Console (**APIs & Services → Credentials**), restrict your Firebase Web API Key under **Application restrictions → Websites** (`https://usage.example.com/*`) and **API restrictions** (*Identity Toolkit API*, *Token Service API* only).
   - Keep `FAMILY_ADMIN_EMAILS` strictly limited to trusted admin Google accounts.
2. **Intranet deployment (`FAMILY_AUTH_MODE=token` or `none`)**:
   - In `token` mode, use a high-entropy `FAMILY_DASHBOARD_TOKEN` (at least 16 characters, e.g. generated by `python -m family_server init` or `openssl rand -hex 24`).
   - Only use `FAMILY_AUTH_MODE=none` inside a trusted private network (LAN / Tailscale / WireGuard), and keep `FAMILY_ALLOW_ANONYMOUS_SETTINGS=0` so web `/settings` stays disabled.
   - Direct private LAN / Tailscale `http://` reporting is convenient on a trusted home/Tailscale network (Tailscale already encrypts traffic over WireGuard); on shared or untrusted networks, put `:8788` behind HTTPS (`tailscale serve`, Caddy, or Nginx) to encrypt member Bearer tokens in transit. Public-internet plaintext `http://` is always blocked by Kanjo clients.
3. **Token Hashing & Network Isolation**:
   - Member Bearer tokens are stored exclusively as SHA-256 digests in `/opt/family-usage/data/family.db`.
   - With Cloudflare Tunnel (`NO_TUNNEL=0`), neither port (8788 or 8787) is exposed on the public internet.

---

<a name="简体中文"></a>
# 简体中文

本指南介绍如何使用 Docker 部署 Kanjo 家庭 / 团队用量服务器，提供两种主流部署方案：

- **方案 A（公网域名，默认）**：Linux VPS + Cloudflare Tunnel + Firebase Google 登录（`FAMILY_AUTH_MODE=google`）。
- **方案 B（内网 / 局域网 / Tailscale，无需域名）**：在内网主机或 NAS 上设置 `NO_TUNNEL=1`，使用共享访问令牌认证（`FAMILY_AUTH_MODE=token`）或受信任内网只读免登录模式（`FAMILY_AUTH_MODE=none`）。

服务器默认启用 `FAMILY_ANTIGRAVITY=auto`：当有成员上报 Antigravity 数据或额度时，自动展示 Google AI Ultra 额度池与「本周期重置以来」标签；若全员仅上报其他 Agent（如 Claude Code、Codex、Cursor 等），则自动隐藏 Antigravity 专属卡片并切换为 Kanjo 中性品牌图标与文案。

---

## 1. 准备工作

### 方案 A：公网 VPS + Cloudflare Tunnel + Google 登录（`google` 模式）

1. **一台装有 Docker 的 Linux VPS**（如 Ubuntu 22.04 / 24.04）。不需要 `docker compose`，标准 `docker` 即可。
2. **一个托管在 Cloudflare 上的域名**（例如 `example.com`），用于配置如 `usage.example.com` 的子域名。
3. **一个 Google Firebase 项目**：
   - 访问 [Firebase 控制台](https://console.firebase.google.com/) 创建新项目。
   - 在左侧进入 **构建 → Authentication**，点击开始，在登录提供方中启用 **Google 登录** 并保存。
   - 在 **Authentication → 设置 → 授权网域** 中，添加你的公网域名（如 `usage.example.com`）。
   - 在 **项目设置（常规）→ 您的应用** 中点击网页图标（`</>`）添加网页应用，复制 Firebase 配置对象：
     ```json
     {
       "apiKey": "AIzaSy...",
       "authDomain": "your-project-id.firebaseapp.com",
       "projectId": "your-project-id",
       "appId": "1:...:web:...",
       "messagingSenderId": "..."
     }
     ```

### 方案 B：内网 / 局域网 / Tailscale（`token` 或 `none` 模式 · 零 Google / 零 Cloudflare）

1. **任意一台装有 Docker（或 Python 3.9+）的 Linux 主机或 NAS**。
2. **无需公网域名、无需 Cloudflare 账号、无需 Firebase 项目**。
3. **内网直连 HTTP 开箱即用**：Kanjo 全平台客户端（CLI、macOS App、Windows App、Linux/Windows 安装脚本）均已原生支持私有局域网 IPv4（`10.0.0.0/8`、`172.16.0.0/12`、`192.168.0.0/16`）、Tailscale（`100.64.0.0/10`）、IPv6 链路本地/ULA 及内网主机名（`*.local`、`*.lan`、`*.internal`、`*.home.arpa`、`*.ts.net` 或单标签主机名如 `nas`）的 `http://` 地址；公网明文 `http://` 仍然严格拦截（公网必须 HTTPS）。（在不可信网络上仍可选用 `tailscale serve` 或 Caddy `tls internal` 加 TLS 反代。）

#### 4 步内网极速上手

1. **一键生成 `family.env`**（自动生成高强度 `FAMILY_DASHBOARD_TOKEN`，默认 `FAMILY_AUTH_MODE=token`、`NO_TUNNEL=1`、`FAMILY_ANTIGRAVITY=auto`）：
   ```bash
   cd /opt/family-usage
   python3 -m family_server init --output family.env
   # 若不挂本机反代、直接暴露局域网端口，追加：
   echo 'PUBLISH_LAN=1' >> family.env
   ```
2. **启动服务端**：
   ```bash
   ./deploy.sh
   # 或不装 Docker 直接运行：
   # python3 -m family_server serve --auth-mode token --api-host 0.0.0.0 --dashboard-host 0.0.0.0
   ```
3. **网页端添加成员与复制命令（全程免 SSH）**：
   浏览器打开 `http://<LAN-IP>:8787`，输入上一步生成的 `FAMILY_DASHBOARD_TOKEN` 登录，进入 **设置 (`/settings`) → 成员与上报令牌**，即可在网页中直接添加成员、轮换/撤销令牌，并一键复制一次性上报令牌及对应 Mac / Windows / Linux 接入命令。
4. **在客户端粘贴 `http://<LAN-IP>:8788`**：
   在 Kanjo macOS / Windows 桌面端设置、安装脚本或 `kanjo report-family` 中直接填入 `http://<LAN-IP>:8788`（例如 `http://192.168.1.10:8788`）和成员令牌即可完成上报。

---

## 2. 隧道与网络配置

### 方案 A：配置 Cloudflare 隧道（Cloudflare Tunnel）

通过 Cloudflare Tunnel，可以在 VPS 防火墙完全不对公网开放任何入站端口的前提下将服务发布到域名。

1. **安装 `cloudflared` 并登录**：
   ```bash
   cloudflared tunnel login
   ```
2. **创建隧道**：
   ```bash
   cloudflared tunnel create family-usage
   ```
   该命令会生成隧道 UUID（例如 `12345678-abcd-1234-abcd-1234567890ab`）并在 `~/.cloudflared/<TUNNEL_ID>.json` 生成凭证文件。
3. **绑定 DNS 记录到隧道**：
   ```bash
   cloudflared tunnel route dns family-usage usage.example.com
   ```
4. **将凭证放入 `cloudflared/` 目录**：
   将 `<TUNNEL_ID>.json` 复制到 `/opt/family-usage/cloudflared/` 目录下。
   `deploy.sh` 会自动根据 `cloudflared/config.yml.template` 生成 `cloudflared/config.yml`：
   - `POST /api/report` 与 `GET /healthz` → `http://family-app:8788`
   - 域名下的其余请求 → `http://family-app:8787`
   - 其他未匹配流量 → HTTP 404

### 方案 B：内网部署（不使用 Cloudflare Tunnel：`NO_TUNNEL=1`）

在 `family.env` 中设置 `NO_TUNNEL=1`，`deploy.sh` 将跳过 `cloudflared`，并按以下规则发布 `8787`（面板）与 `8788`（上报接口）：
- **配合本机 TLS 反代（推荐）**：不设置 `PUBLISH_LAN` / `PUBLISH_BIND` / `PUBLISH_TAILSCALE`，脚本默认仅绑定 `127.0.0.1:8787` 与 `127.0.0.1:8788`。
  - Caddy 示例（内网自签证书）：
    ```caddyfile
    usage.lan {
        tls internal
        handle /api/report {
            reverse_proxy 127.0.0.1:8788
        }
        handle /healthz {
            reverse_proxy 127.0.0.1:8788
        }
        handle {
            reverse_proxy 127.0.0.1:8787
        }
    }
    ```
  - 或使用 Tailscale Serve（自动签发 `https://<machine>.ts.net` 证书）：
    ```bash
    tailscale serve --bg --set-path /api/report http://127.0.0.1:8788/api/report
    tailscale serve --bg --set-path /healthz http://127.0.0.1:8788/healthz
    tailscale serve --bg http://127.0.0.1:8787
    ```
- **直接绑定 Tailscale IP**：设置 `PUBLISH_TAILSCALE=1` 与 `TAILSCALE_IP=100.x.y.z`。
- **直接暴露到局域网**：设置 `PUBLISH_LAN=1`（监听 `0.0.0.0:8787` 和 `0.0.0.0:8788`）或 `PUBLISH_BIND=192.168.1.50`。
  - 当通过纯 HTTP（如 `http://192.168.1.50:8787`）访问 `token` 模式面板时，服务端会自动使用非 `__Host-`、非 `Secure` 的 `family_session` Cookie、省略 HSTS 响应头，并在未设置 `FAMILY_PUBLIC_ORIGIN` 时校验同 Host 的 `Origin` / `Sec-Fetch-Site`，确保局域网浏览器可正常登录。

---

## 3. 配置环境变量 (`family.env`)

在服务器上创建 `/opt/family-usage/family.env`。

> [!IMPORTANT]
> **`family.env` 中的值是原义字面量（不要加引号）**：Docker 在读取 `--env-file` 时不会剥除单引号或双引号。请直接书写字面值（例如 `FAMILY_PUBLIC_ORIGIN=https://usage.example.com` 和 `FIREBASE_WEB_CONFIG_JSON={"apiKey":...}`，**不要**写成 `'{"apiKey":...}'`）。

### 模板 A：公网 Cloudflare Tunnel + Google 登录（`FAMILY_AUTH_MODE=google`）

```bash
# 认证模式：google（默认）、token 或 none
FAMILY_AUTH_MODE=google

# Antigravity 额度池展示模式：auto（默认）、on 或 off
FAMILY_ANTIGRAVITY=auto

# 服务器公网访问地址（google 模式下必填）
FAMILY_PUBLIC_ORIGIN=https://usage.example.com

# Firebase Web 应用 JSON 配置（单行紧凑 JSON，两端切勿包裹引号）
FIREBASE_WEB_CONFIG_JSON={"apiKey":"AIzaSy...","authDomain":"your-project-id.firebaseapp.com","projectId":"your-project-id","appId":"1:...:web:...","messagingSenderId":"..."}

# 授权管理员 Google 邮箱列表（英文逗号分隔，不区分大小写）
FAMILY_ADMIN_EMAILS=admin@example.com

# Cloudflare Tunnel ID（与 cloudflared/<TUNNEL_ID>.json 文件名一致）
TUNNEL_ID=12345678-abcd-1234-abcd-1234567890ab

# 可选：统计周期的时区（默认：America/Toronto）
FAMILY_TIMEZONE=America/Toronto

# 可选：是否额外将 8787 面板端口发布到 Tailscale IP（0 为不发布）
PUBLISH_TAILSCALE=0
# TAILSCALE_IP=100.x.y.z
```

### 模板 B：内网共享访问令牌认证（`FAMILY_AUTH_MODE=token`）

```bash
NO_TUNNEL=1
FAMILY_AUTH_MODE=token
FAMILY_ANTIGRAVITY=auto

# 单个访问令牌或逗号分隔的多令牌（建议至少 16 位字符）
# 可用以下命令生成：openssl rand -hex 24
FAMILY_DASHBOARD_TOKEN=replace-with-strong-random-token

# 可选：若挂在固定 HTTPS 反代域名下可填写；局域网直接 IP 访问请留空
# FAMILY_PUBLIC_ORIGIN=https://usage.lan

# 端口发布：留空仅绑定 127.0.0.1（供 Caddy/Nginx/Tailscale Serve 反代），
# 或设置 PUBLISH_LAN=1 / PUBLISH_BIND=192.168.x.x / PUBLISH_TAILSCALE=1
PUBLISH_LAN=1

FAMILY_TIMEZONE=Asia/Shanghai
```

### 模板 C：受信任内网免登录只读面板（`FAMILY_AUTH_MODE=none`）

```bash
NO_TUNNEL=1
FAMILY_AUTH_MODE=none
FAMILY_ANTIGRAVITY=auto
PUBLISH_LAN=1

# none 模式下 /settings 默认禁用（403），请通过 CLI `settings set` 修改周期设置。
# 仅在完全受信任的单人/封闭内网且确需网页修改设置时设为 1：
FAMILY_ALLOW_ANONYMOUS_SETTINGS=0
```

### Antigravity 展示模式说明（`FAMILY_ANTIGRAVITY`）

- **`auto`（默认）**：仅当至少一名活跃成员上报了 Antigravity 数据（`quota_windows.antigravity`、`plans` / `by_agent` / `scope.agents` 中含 `antigravity`）时，才显示 Antigravity 额度池卡片、「本周期重置以来」周期标签、配额预测提示与 Antigravity 图标；否则自动隐藏并切换为 Kanjo 中性品牌样式（`/static/kanjo-favicon.svg`）。
- **`on`**：始终展示 Antigravity 额度池卡片与相关标签。
- **`off`**：始终隐藏 Antigravity 额度池卡片、「本周期重置以来」标签与配额预测提示，使用 Kanjo 中性品牌样式。

---

## 4. 部署与验证

1. **将服务端目录同步到主机**：
   ```bash
   # 在本地项目根目录下：
   rsync -avz family-server/ user@your-host:/opt/family-usage/
   ```
2. **运行部署脚本**：
   ```bash
   cd /opt/family-usage
   bash deploy.sh
   ```
   脚本将创建 Docker 网络 `family-net`、构建镜像 `family-usage-app`、启动 `family-app`，并在未设置 `NO_TUNNEL=1` 时启动 `family-cloudflared`。
3. **验证健康检查接口**：
   ```bash
   curl -i https://usage.example.com/healthz
   # 或内网直连验证：
   curl -i http://127.0.0.1:8788/healthz
   # 预期返回：HTTP 200 {"status":"ok"}
   ```
4. **访问面板**：
   - **`google` 模式**：打开 `https://usage.example.com/`，使用 `FAMILY_ADMIN_EMAILS` 白名单内的 Google 账号登录。
   - **`token` 模式**：打开面板地址，输入 `FAMILY_DASHBOARD_TOKEN` 中配置的访问令牌。
   - **`none` 模式**：直接打开面板只读浏览。如需配置计费周期起始日、统计起始日或时区，使用 CLI：
     ```bash
     docker exec family-app python -m family_server settings get
     docker exec family-app python -m family_server settings set --cycle-anchor-day 15 --timezone Asia/Shanghai
     ```

---

## 5. 成员管理与客户端接入

成员上报令牌在服务器端生成，以 SHA-256 单向哈希存储在 SQLite 数据库中。无论面板采用 `google`、`token` 还是 `none` 模式，`POST /api/report` 上报接口始终强制校验成员个人 Bearer 令牌。

### 添加与管理成员

- **推荐（网页端操作，全程免 SSH）**：登录面板后进入 **设置 (`/settings`) → 成员与上报令牌**（`google` 与 `token` 模式均支持），可直接添加成员、轮换或撤销令牌，并一键复制仅显示一次的上报令牌及各平台接入命令。
- **命令行方式（可选）**：

```bash
# 添加成员（令牌仅打印这一次）
docker exec family-app python -m family_server member add "Alice"

# 作废成员
docker exec family-app python -m family_server member revoke "Alice"

# 查看或移除已退役的旧电脑
docker exec family-app python -m family_server device list --member "Alice"
docker exec family-app python -m family_server device remove --member "Alice" --device <DEVICE_ID>

# 合并同一人的两个成员记录
docker exec family-app python -m family_server member merge --from "Windows VM" --into "Payton Mac"
docker exec family-app python -m family_server member tokens --member "Payton Mac"
```

### 发送给成员的信息

将以下内容发给家庭或团队成员：
1. **服务器地址**：公网 `https://usage.example.com`，或内网/局域网/Tailscale 地址 `http://<LAN-IP>:8788`（如 `http://192.168.1.10:8788`、`http://100.x.y.z:8788`；公网明文 `http://` 会被客户端拒绝）
2. **个人专属令牌**（例如 `kanjo_fam_...`）
3. 对应的客户端接入指引，并说明建议选择的 **统计 Agent 范围**（全新安装默认 `all`）：
   - `all` —— 全部 agent（全新安装默认）
   - `all,-antigravity` —— 全部 agent（不含 Antigravity，适合统计 Claude Code、Codex、Cursor 等）
   - `antigravity` —— 仅 Antigravity（适合 Google AI Ultra 家庭组）

- **Mac / Windows 桌面端用户**：
  1. 打开 Kanjo → 设置 → **家庭用量**。
  2. 打开开关，在模式中选择 **加入家庭**。
  3. 填入服务器地址（`https://usage.example.com` 或局域网 `http://192.168.1.10:8788`），粘贴你的令牌（安全保存在 macOS 钥匙串 / Windows 凭据管理器中）。
  4. 可选填写显示名（例如 `Alice (MacBook)`），并在 **统计 Agent** 中选择 `全部 agent`、`全部 agent（不含 Antigravity）`、`仅 Antigravity` 或 `自定义选择…`。
  5. 点击 **立即上报** 测试连通性。

- **Windows PowerShell 脚本用户**：
  打开 PowerShell（普通用户权限即可，无需管理员），运行：
  ```powershell
  powershell -ExecutionPolicy Bypass -NoProfile -Command '$f=Join-Path $env:TEMP kanjo-family.ps1; irm https://github.com/mammut001/kanjo/releases/latest/download/install-family-windows.ps1 -OutFile $f; & $f -Server https://usage.example.com'
  # 或局域网 / Tailscale 内网：
  powershell -ExecutionPolicy Bypass -NoProfile -Command '$f=Join-Path $env:TEMP kanjo-family.ps1; irm https://github.com/mammut001/kanjo/releases/latest/download/install-family-windows.ps1 -OutFile $f; & $f -Server http://192.168.1.10:8788'
  ```
  如需直接指定统计范围（例如排除 Antigravity），追加 `-Agents "all,-antigravity"`（或 `-Agents "all"`）：
  ```powershell
  ... & $f -Server https://usage.example.com -Agents "all,-antigravity"
  ```
  在提示处粘贴令牌。脚本会自动在后台注册每 30 分钟静默上报的定时任务。

- **Linux / CLI 用户**：
  ```bash
  bash <(curl -fsSL https://raw.githubusercontent.com/mammut001/kanjo/main/scripts/install-family-linux.sh) --server https://usage.example.com --agents all,-antigravity
  # 或局域网 / Tailscale 内网：
  bash <(curl -fsSL https://raw.githubusercontent.com/mammut001/kanjo/main/scripts/install-family-linux.sh) --server http://192.168.1.10:8788
  ```
  或配置环境变量 `KANJO_FAMILY_TOKEN` 后直接运行 `kanjo report-family --url http://192.168.1.10:8788 --agents all`。

*(注：管理员自己本机的 Mac 也可以切回「加入家庭」，填入自己的令牌将用量一同上报！)*

---

## 6. 安全加固建议

1. **公网模式（`FAMILY_AUTH_MODE=google`）**：
   - 在 Google Cloud 控制台（**API 和服务 → 凭据**）为 Firebase Web API Key 添加 **网站限制**（`https://usage.example.com/*`）与 **API 限制**（仅 *Identity Toolkit API* 与 *Token Service API*）。
   - `FAMILY_ADMIN_EMAILS` 仅填写受信任的管理员 Google 邮箱。
2. **内网模式（`FAMILY_AUTH_MODE=token` / `none`）**：
   - `token` 模式下请使用至少 16 位的高熵随机令牌（推荐用 `python -m family_server init` 自动生成或 `openssl rand -hex 24`）。
   - `none` 模式仅应在完全受信任的内网 / VPN（LAN / Tailscale / WireGuard）中开启，并保持 `FAMILY_ALLOW_ANONYMOUS_SETTINGS=0` 以禁用匿名网页修改设置。
   - 在可信家庭局域网或 Tailscale（底层已由 WireGuard 加密）上可直接用 `http://<LAN-IP>:8788` 上报；若处于共享或非完全可信的内网环境，仍建议为 `:8788` 套上 HTTPS 反代（`tailscale serve`、Caddy 或 Nginx）保护传输中的成员令牌。公网明文 `http://` 始终被 Kanjo 客户端严格拦截。
3. **令牌哈希与网络隔离**：
   - 所有客户端 Bearer 令牌在 `/opt/family-usage/data/family.db` 中均仅保存 SHA-256 哈希，明文绝不落盘、不记日志。
   - 在 Cloudflare Tunnel 模式（`NO_TUNNEL=0`）下，8788 与 8787 端口均不向公网网卡暴露。
