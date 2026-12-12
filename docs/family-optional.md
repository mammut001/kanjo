# 家庭用量 · 可选功能、可选 Antigravity 与内网部署说明

> 目标：
> 1. Kanjo 的普通用户默认完全看不到、也不会触发家庭上报；想用的人打开开关后可加入别人或自己部署服务器。
> 2. **可选 Antigravity**：不依赖 Antigravity / Google AI Ultra 的团队或家庭，可在客户端排除 Antigravity（`all,-antigravity` 或 `all`），服务端自动隐藏 Antigravity 额度池卡片与相关文案。
> 3. **可选 Google 登录 / 内网部署**：无需公网域名与 Firebase 项目，即可在内网部署共享令牌（`FAMILY_AUTH_MODE=token`）或受信任内网免登录（`FAMILY_AUTH_MODE=none`）的家庭用量服务器。

## 现状（要改的原因）

- Mac 设置里的开关已经默认关闭，但**服务器地址默认是 `https://usage.paytonpei.top`**：别人打开开关、粘贴令牌，就会往我们的服务器发数据。
- Windows 安装脚本 `-Server` 默认也是我们的域名。
- 服务端代码里写死了我们的值：`FAMILY_PUBLIC_ORIGIN` 默认 `usage.paytonpei.top`；Firebase 项目默认 `kanjo-family-usage`；CSP 的 `frame-src` 直接写了 `kanjo-family-usage.firebaseapp.com`。别人用自己的 Firebase 项目部署，Google 登录会被 CSP 拦掉。
- `family-server/README.md` 写的是我们这台 VPS 的具体配置，别人照着没法部署。

## 1. Mac App

- 开关保持**默认关闭**。关闭时只显示开关和一行说明：「把用量汇总报给你自己或家人搭的服务器，用于共享套餐（如 Google AI Ultra）。默认关闭。」
- 打开后，先显示两个选项：
  1. **加入家庭**：管理员会给你服务器地址和令牌。显示地址输入框（**默认空**，占位 `https://usage.example.com`）、令牌、显示名、「立即上报」。
  2. **自己当管理员**：一段简短说明（需要一台 VPS、一个域名、一个 Firebase 项目），加一个「查看部署教程」按钮，打开 GitHub 上的 `family-server/DEPLOY.md`。
- 地址为空或不合法时**不上报**，状态写「未填写服务器地址」。
- **老用户迁移**（保证我们家现有成员不断）：如果开关已经打开，但地址从没手动填过（用的是旧默认值），升级时一次性把 `https://usage.paytonpei.top` 写进设置。开关没开过的人什么都不写。

## 2. Windows 安装脚本

- 去掉 `-Server` 的默认值。没传时交互式询问服务器地址（支持 `https://` 以及私有局域网 / Tailscale / `.local` `http://`，严格拒绝公网明文 `http://`）；用 `-NoPrompt` 又没传，就报错退出。
- 管理员发给成员的命令带上地址：
  `... & $f -Server https://usage.example.com`（或内网 `-Server http://192.168.1.10:8788`）

## 3. CLI

- `report-family --url` 本来就必须写，不变。
- README 和帮助文字里的示例地址统一换成 `https://usage.example.com`。

## 4. 服务端（family-server）

- 去掉所有我们家的默认值：
  - `FAMILY_PUBLIC_ORIGIN`、`FIREBASE_PROJECT_ID`、`FIREBASE_WEB_CONFIG_JSON` 都改成**必填**，缺了就启动失败并说明缺哪个；
  - CSP `frame-src` 改为根据 `authDomain` 生成。
- 我们自己 VPS 上的 `family.env` 已经填了这些值，部署后行为不变（上线前我会核对）。
- `deploy.sh` 的安装目录允许通过环境变量覆盖，默认仍是 `/opt/family-usage`。
- 新写 **`family-server/DEPLOY.md`**（中英文），面向第一次搭的人：
  1. 准备：一台装好 Docker 的 VPS；一个托管在 Cloudflare 的域名；一个 Firebase 项目（开启 Google 登录，把你的域名加进授权域名）。
  2. 建 Cloudflare Tunnel，把 `你的域名` 指向容器（附 cloudflared 配置模板）。
  3. 填 `family.env`（模板，全部用占位符）。
  4. 运行 `deploy.sh`，打开 `https://你的域名/healthz` 检查。
  5. 给成员建令牌：`member add`，把「地址 + 令牌 + Mac/Windows 加入步骤」发给对方。
  6. 安全提示：限制 Firebase API key 的来源和可用 API；只放行管理员邮箱。
- `family-server/README.md` 只保留架构和安全说明，改用占位符；我们家的具体配置（域名、隧道 ID、邮箱）不放进仓库，记在我的项目笔记里。

## 5. README

- 「家庭用量」一节开头写明：**可选，默认关闭，需要自己（或家人）部署服务器**。
- 分两块：
  - **加入家庭**：问管理员要地址和令牌，按 Mac / Windows 两行操作；
  - **自己部署**：链接到 `family-server/DEPLOY.md`。
- 不再出现「我们家是 usage.paytonpei.top」这类说法。

## 6. 测试

- Swift：默认地址为空时不上报；迁移只在「已开启且没填过地址」时写入旧地址；地址校验。
- 服务端：缺少必填环境变量时启动失败；CSP 按 authDomain 生成。
- Windows CI：带 `-Server` 能装好；`-NoPrompt` 且没给 `-Server` 时退出码非 0。
- 上线后：用我们的 VPS 跑一次部署，Google 登录和成员上报都正常。

## 7. 可选 Antigravity 追踪（客户端与服务端）

对不使用 Google AI Ultra / Antigravity、只想汇总 Claude Code / Codex / Cursor 等其他编程工具用量的家庭或团队：

### 客户端统计范围（`--agents` 与设置选择器）

- **CLI**（向后兼容：未配置 `family.agents` 时默认仍为 `["antigravity"]`）：
  - 支持 `all,-<agent>` 排除语法：
    - `kanjo report-family --url https://usage.example.com --agents all,-antigravity`（上报除 Antigravity 外的全部 agent）
    - `kanjo report-family --url https://usage.example.com --agents all`（上报全部 agent）
    - `kanjo export --family-report --agents all,-antigravity`
  - 持久化配置：`kanjo config set family.agents "all,-antigravity"`（或在 `attribution.toml` 中配置 `[family] agents = ["all", "-antigravity"]`）。
- **macOS 与 Windows 桌面端设置**：
  - 「统计 Agent」选择器提供 3 个预设选项：
    1. **仅 Antigravity**（`antigravity`）
    2. **全部 agent（不含 Antigravity）**（`all,-antigravity`）
    3. **全部 agent**（`all`）
  - 若用户此前通过 CLI 配置了自定义 agent 列表，界面会保留展示而不覆盖。
- **Linux / Windows 安装脚本**：
  - Linux：`scripts/install-family-linux.sh --agents all,-antigravity`（交互安装时也可选范围；排除 `antigravity` 时自动跳过 `~/.gemini` 缺失警告，并将 `KANJO_FAMILY_AGENTS` 写入 `~/.config/kanjo-family/report.env`）。
  - Windows：`scripts/install-family-windows.ps1 -Server https://usage.example.com -Agents "all,-antigravity"`（交互安装时可选择范围，并传递给计划任务与首次上报）。

### 服务端展示控制（`FAMILY_ANTIGRAVITY`）

- **`FAMILY_ANTIGRAVITY=auto`（默认）**：自动检测活跃成员报文。只要任意成员上报了 `quota_windows.antigravity`、`plans` 含 `antigravity`、`by_agent` 含 Antigravity 用量或 `scope.agents` 显式列出 `antigravity`，即展示额度池卡片与 `since_reset`（「本周期重置以来」）周期；否则自动隐藏额度池与预测提示，改用 Kanjo 中性文案与 `/static/kanjo-favicon.svg`。
- **`FAMILY_ANTIGRAVITY=on` / `off`**：强制一直开启或一直关闭 Antigravity 专属 UI。

---

## 8. 内网共享令牌与无隧道部署（`NO_TUNNEL=1` · 零 Google / 零 Cloudflare）

当服务器运行在公司内网、家庭局域网或 Tailscale 私网，不方便申请公网域名或配置 Firebase Google 登录时，4 步即可完成端到端部署与成员接入：

1. **一键初始化配置**：
   - 运行 `python -m family_server init`，自动生成 `family.env`（`0600` 权限），写入随机高强度 `FAMILY_DASHBOARD_TOKEN`、`FAMILY_AUTH_MODE=token`、`NO_TUNNEL=1`、`FAMILY_ANTIGRAVITY=auto`（无需 `FIREBASE_WEB_CONFIG_JSON`、`FAMILY_ADMIN_EMAILS` 与 `TUNNEL_ID`；`FAMILY_PUBLIC_ORIGIN` 可选）。
2. **启动服务端**：
   - 通过 `./deploy.sh`（配合 `PUBLISH_LAN=1` / `PUBLISH_BIND` / `PUBLISH_TAILSCALE=1`，或默认绑定 `127.0.0.1` 配合 `tailscale serve` / Caddy）或直接 `python -m family_server serve` 启动。
3. **网页端登录并管理成员与令牌（免 SSH）**：
   - 浏览器打开 `http://<LAN-IP>:8787`，输入 `FAMILY_DASHBOARD_TOKEN` 登录（`/login` 为纯本地令牌输入框，零外部脚本；局域网纯 HTTP 自动使用 `family_session` Cookie、省略 HSTS 并按请求 `Host` 校验 CSRF）。
   - 进入 **设置 (`/settings`) → 成员与上报令牌**，即可添加成员、轮换/撤销令牌，并一键复制一次性上报令牌与各平台客户端命令，无需 SSH 到服务器敲命令行。
   - 若选用受信任内网免登录只读模式（`FAMILY_AUTH_MODE=none`），`/settings` 默认返回 `403` 防止匿名修改，管理员通过 CLI 管理配置：
     ```bash
     docker exec family-app python -m family_server settings get
     docker exec family-app python -m family_server settings set --cycle-anchor-day 15 --timezone Asia/Shanghai
     ```
     仅在完全受信任的单人/封闭内网时，才可选设置 `FAMILY_ALLOW_ANONYMOUS_SETTINGS=1`。
4. **客户端直接填写局域网 / Tailscale 地址**：
   - 在 Kanjo CLI、macOS 应用、Windows 应用及 Linux/Windows 安装脚本中直接填入 `http://<LAN-IP>:8788`（例如 `http://192.168.1.10:8788`、`http://100.x.y.z:8788` 或 `http://nas.local:8788`）和成员令牌即可上报。
   - 客户端仅对回环地址、RFC 1918 私网、Tailscale/CGNAT（`100.64.0.0/10`）、IPv6 链路本地/ULA 及内网主机名（`*.local`、`*.lan`、`*.internal`、`*.home.arpa`、`*.ts.net`、单标签主机名）放行明文 `http://`（并展示非阻塞内网安全提示）；**公网明文 `http://` 始终严格拦截**（公网仍必须 HTTPS），且 `POST /api/report` 仍严格校验每位成员的独立 Bearer 令牌。

---

## 不做

- 不做「一键部署到 VPS」的脚本或托管服务，只写教程。
- 不提供公共服务器。
