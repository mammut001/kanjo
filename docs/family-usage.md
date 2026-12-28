# 家庭用量汇总（Family usage）规则草案

> 目的：家庭或团队成员电脑上的 Kanjo 把用量汇总报到自建服务器，管理员在一个面板上看到每个人用了多少；若成员使用 Google AI Ultra / Antigravity，还可自动展示共享额度池还剩多少、被谁用掉的。
> 本文记录家庭用量汇总的架构与功能设计（含公网 Cloudflare Tunnel + Google 登录、内网令牌/免登录模式，以及可选 Antigravity 追踪与客户端范围选择）。

## 0. 已经做好的

- Cloudflare Tunnel `family-usage`（id `<tunnel-id>`），凭证在 VPS `/opt/family-usage/cloudflared/`。
- DNS：`usage.example.com` → 这条隧道。隧道尚未启动。
- VPS（vps-greencloud）：Ubuntu 26.04，Docker 在跑，**没有 docker compose**，Tailscale IP `<tailscale-ip>`，对外只开 22。

## 1. 总体结构

支持 **公网域名（Cloudflare Tunnel + Google 登录）** 与 **内网自建（无隧道 + 共享令牌 / 只读免登录）** 两种部署拓扑：

### 方案 A：公网统一域名（默认，`FAMILY_AUTH_MODE=google`）

```
成员的设备（Kanjo） ──HTTPS POST──▶ usage.example.com/api/report ──Cloudflare Tunnel──▶ app 容器 :8788（只接上报）
管理员（任意浏览器） ──HTTPS GET───▶ usage.example.com/ ──────────Cloudflare Tunnel──▶ app 容器 :8787（登录 & 面板）
```

- **全站走统一公网域名**：`https://usage.example.com/`。无需配置 Tailscale 即可从任意网络访问面板。
- **内部监听均不开放公网端口**：
  - Cloudflare Tunnel ingress：
    - `^/api/report$` 和 `^/healthz$` → `http://family-app:8788`（上报接口）
    - 域名 `usage.example.com` 下其余所有请求 → `http://family-app:8787`（面板与认证）
    - 其他兜底 `http_status:404`
- **面板由 Firebase Google Sign-In 认证保护**：服务端校验 Firebase ID Token，只有在授权白名单（`FAMILY_ADMIN_EMAILS`）内的邮箱才能换取 Session Cookie。

### 方案 B：内网 / 局域网 / Tailscale（`NO_TUNNEL=1` + `FAMILY_AUTH_MODE=token` 或 `none`）

- 无需域名、无需 Cloudflare 账号、无需 Firebase 项目，4 步即可完成部署与接入：
  1. 运行 `python -m family_server init` 自动生成 `family.env`（`0600`，自动生成高强度 `FAMILY_DASHBOARD_TOKEN`，默认 `FAMILY_AUTH_MODE=token`、`NO_TUNNEL=1`、`FAMILY_ANTIGRAVITY=auto`）。
  2. 通过 `./deploy.sh`（或 `python -m family_server serve`）启动服务。
  3. 浏览器打开 `http://<LAN-IP>:8787` 输入仪表板令牌登录，进入 **设置 (`/settings`) → 成员与上报令牌**，直接在网页端添加成员、轮换/撤销令牌并一键复制令牌与各平台接入命令（无需 SSH 执行 CLI 命令）。
  4. 成员在 Kanjo CLI、macOS、Windows 应用或安装脚本中直接填写 `http://<LAN-IP>:8788`（或 Tailscale `http://100.x.y.z:8788` / `*.local` / `*.ts.net`）。
- **认证模式**：
  - **`FAMILY_AUTH_MODE=token`**：通过共享访问令牌（`FAMILY_DASHBOARD_TOKEN`，支持逗号分隔多令牌）登录面板。支持 HTTPS 反代或局域网纯 HTTP（`http://192.168.x.x:8787`，自动降级为非 `__Host-` Cookie `family_session` 并省略 HSTS）。
  - **`FAMILY_AUTH_MODE=none`**：受信任内网免登录只读面板，默认禁用 `/settings`（`403`），管理员通过 CLI `python -m family_server settings get|set` 修改周期配置（可选 `FAMILY_ALLOW_ANONYMOUS_SETTINGS=1` 放开网页设置）。
- **客户端私网 HTTP 支持与公网安全限制**：全平台客户端（Mac App、Windows App、Linux/Windows 安装脚本、CLI）允许对回环地址、RFC 1918 私网（`10/8`、`172.16/12`、`192.168/16`）、Tailscale/CGNAT（`100.64/10`）、IPv6 链路本地/ULA 及内网域名（`*.local`、`*.lan`、`*.internal`、`*.home.arpa`、`*.ts.net` 与单标签主机名）使用明文 `http://`（并在界面显示非阻塞内网提示），同时**严格拦截公网明文 `http://`**（公网必须使用 `https://`）；`POST /api/report` 仍始终校验每位成员的独立 Bearer 令牌。
- 家人什么都不用装，只在 Kanjo 客户端里填地址和令牌。

## 2. 上报内容（隐私）

只发汇总数字，和网站公开汇总同一口径：

- **不发**：项目名、路径、仓库地址、分支、会话 id、会话标题、对话内容、账号邮箱。
- **发**：
  - `member_label`：成员在 Kanjo 里自己填的显示名（可空，服务器以令牌对应的名字为准）
  - `generated_at`、`timezone`、`generated_by`
  - `summary`：现有公开汇总的结构（`all_time` / `months` / `weeks`），外加 `days`（最近 62 天，结构同 Period，`period` 为 `YYYY-MM-DD`，便于服务端计算当前与上一计费周期）
  - `quota_windows`：Kanjo 现有的额度窗口原样上报（Antigravity 周窗口 / 5 小时窗口 / extra_windows 等，各 agent 都带）
  - `plans`：各 agent 的订阅档位标签（如 "Google AI Ultra"），**不带 account 字段**
  - `scope`：上报统计范围。现有未配置 `family.agents` 的老配置文件保持向后兼容（默认仅 Antigravity）；全新运行 Linux/Windows 安装脚本或在 Mac/Windows 桌面端首次打开家庭用量开关时，会自动默认配置为 `all`（全部 agent）；支持配置或通过 `--agents` 指定 `all`、`all,-antigravity`（排除 Antigravity，仅报其他 agent）、`antigravity`，或在全部 31 个 Kanjo 支持的 agent 中自定义多选；自定起始日可选
- Kanjo CLI 新命令输出这份文档：`kanjo export --family-report`（与 `--mobile`、`--public-summary` 互斥）。CONTRACT.md 新增一节写结构。

## 3. 服务器（第一批）

代码放在 kanjo 仓库新目录 `family-server/`（和契约一起维护），部署到 VPS `/opt/family-usage/`。

- **技术**：Python 3（标准库 `http.server` + `sqlite3`，不引第三方依赖），镜像 `python:3.14-slim`。一个进程开两个监听：
  - `0.0.0.0:8788`（容器内）上报 API，在 Cloudflare Tunnel 模式下不发布到宿主端口；在 `NO_TUNNEL=1` 模式下按 `PUBLISH_BIND` / `PUBLISH_TAILSCALE=1` / `PUBLISH_LAN=1` / 默认 `127.0.0.1` 发布
  - `0.0.0.0:8787`（容器内）面板，在 Cloudflare Tunnel 模式下默认不发布（保留 `PUBLISH_TAILSCALE=1` 可选直连）；在 `NO_TUNNEL=1` 模式下同上发布
- **部署脚本** `family-server/deploy.sh`：只用 `docker network create` / `docker build` / `docker run --restart unless-stopped`，不装 compose。幂等（重复运行会替换容器、保留数据卷）。从 `/opt/family-usage/family.env` 读取环境变量。支持 `NO_TUNNEL=1` 跳过 `cloudflared`，并支持 `FAMILY_AUTH_MODE`（`google|token|none`）、`FAMILY_DASHBOARD_TOKEN`、`FAMILY_ANTIGRAVITY`（`auto|on|off`）、`FAMILY_ALLOW_ANONYMOUS_SETTINGS`、`PUBLISH_LAN`、`PUBLISH_BIND`。
- **存储**：SQLite 文件在宿主 `/opt/family-usage/data/family.db`。
  - `members(id, name, token_sha256, created_at, revoked_at)`
  - `reports(member_id, received_at, generated_at, payload_json)`：每个成员保留最新一份 + 每天最后一份（历史 90 天，自动清理更早的）
  - `sessions(id_hash, email, created_at, expires_at)`：服务端 7 天会话存储，只存 session id 的 SHA-256 哈希
  - `settings(key, value)`：服务端管理设置（键值存储）：
    - `cycle_anchor_day`：计费周期起始日（1–31；较短月份遇无该日自动使用当月最后一天）
    - `tracking_start`：可选 YYYY-MM-DD，早于该日期的历史用量在看板各处完全忽略（例外：起始日早于约两个月前时，「全部」里起始月只有整月数据，按整月计入并注明）
    - `timezone`：IANA 时区名称（默认读取环境变量 `FAMILY_TIMEZONE`，兜底 `America/Toronto`；使用 `zoneinfo` 校验）
- **令牌与认证**：
  - 一键初始化：`python -m family_server init` 自动生成 `family.env`（`0600`），默认 `FAMILY_AUTH_MODE=token`、`NO_TUNNEL=1`、`FAMILY_ANTIGRAVITY=auto` 与随机 `FAMILY_DASHBOARD_TOKEN`。
  - 上报令牌管理：可在网页端 **设置 (`/settings`) → 成员与上报令牌** 直接添加成员、轮换/撤销令牌并一键复制令牌和客户端命令（零 SSH），也支持 CLI `docker exec family-app python -m family_server member add <名字>`、`member list`、`member revoke <名字>`。只存 SHA-256，不存明文。
  - 面板认证模式（`FAMILY_AUTH_MODE`，默认 `google`）：
    - **`google`（默认）**：
      - `GET /login`：加载 Firebase JS SDK v11.0.0 模块化构建，通过 GoogleAuthProvider 弹窗登录，获取 `idToken`，POST 到 `/auth/session`，并在客户端立即登出 Firebase（服务端 session 为单一真理来源）。中文显示错误信息。
      - `POST /auth/session`：纯 Python 服务端验证 RSASSA-PKCS1-v1_5 SHA-256 签名，从 Google JWKs 端点缓存公钥；校验 claims 与 `FAMILY_ADMIN_EMAILS` 白名单。验证成功签发 32 字节会话，设置 `__Host-family_session` 安全 Cookie（7 天过期，Path=/; Secure; HttpOnly; SameSite=Strict）。
      - `POST /auth/logout`：注销会话并清除 Cookie。
    - **`token`（内网共享访问令牌）**：
      - 必填 `FAMILY_DASHBOARD_TOKEN`（单个或逗号分隔多令牌，服务端使用 `hmac.compare_digest` 恒定时间校验，少于 16 位打印启动警告）。不依赖 Firebase/Google，`FAMILY_PUBLIC_ORIGIN` 可选，CSP 收紧为仅 `'self'`。
      - `GET /login`：渲染纯本地访问令牌登录页（`/static/token-login.js`，零外部脚本）。
      - `POST /auth/session`：限流 10 次/分钟/IP，支持 JSON `{"token": "..."}` 或表单 `token=...`，校验通过后写入会话库（哨兵邮箱 `__token__`）并设置 Cookie：HTTPS 下用 `__Host-family_session` + HSTS，局域网纯 HTTP 下自动改用 `family_session`（无 `Secure`）且省略 HSTS。
    - **`none`（受信任内网免登录只读模式）**：
      - `GET /` 直接免登录展示面板（无登出按钮）；`GET /login` 302 跳转 `/`；`/auth/*` 返回 `404`；启动时输出醒目安全警告。
      - `GET/POST /settings` 默认返回 `403`（隐藏界面「设置」按钮），仅当显式设置 `FAMILY_ALLOW_ANONYMOUS_SETTINGS=1` 时放开。
  - 管理设置与 CLI：
    - `GET/POST /settings`：配置 `cycle_anchor_day`（1–31）、`tracking_start`（可选起始日）、`timezone`。
    - CLI 子命令 `python -m family_server settings get` 与 `settings set [--cycle-anchor-day 1-31] [--tracking-start YYYY-MM-DD | --clear-tracking-start] [--timezone IANA]`：便于内网只读模式或自动化运维。
  - 可选 Antigravity 追踪（`FAMILY_ANTIGRAVITY=auto|on|off`，默认 `auto`）：
    - `auto`：当任意活跃成员上报了非空 `quota_windows.antigravity`、`plans` 含 `antigravity`、`by_agent` 含 `antigravity` 用量或 `scope.agents` 显式列出 `antigravity` 时开启 Antigravity 界面；否则自动隐藏额度池卡片、`since_reset` 周期标签与配额预测提示，并使用中性 Kanjo 文案与 `/static/kanjo-favicon.svg`。
    - `on` / `off`：强制开启或关闭 Antigravity 专属界面。
- **防护加固**：
  - SQL 参数化：全库无拼接。
  - HTML 转义：所有动态插值均经 `html.escape()`，无内联事件监听器，登录页脚本抽取为外部独立静态文件 `/static/login.js`。
  - 安全响应头：全页面注入 Content-Security-Policy、Strict-Transport-Security (max-age=31536000)、X-Content-Type-Options nosniff、Referrer-Policy no-referrer、Cross-Origin-Opener-Policy same-origin-allow-popups，认证页面带 Cache-Control: no-store。
  - CSRF 保护：面板所有 POST 请求必须匹配 `Origin: FAMILY_PUBLIC_ORIGIN` 或 `Sec-Fetch-Site: same-origin`，否则一律 403。
  - 请求体上限：`/auth/session` 限制 64 KB。
  - 频控：`/auth/session` 按客户端 IP 限制每分钟 10 次。只有 `google` 模式（经 Cloudflare Tunnel）相信 `CF-Connecting-IP`；`token` 模式用实际连接的地址，所以放在反向代理后面时，所有人共用这 10 次。
- **上报接口** `POST /api/report`：
  - `Authorization: Bearer <令牌>`；令牌无效或已作废 → 401。
  - 请求体 ≤ 2 MB，JSON，`kind == "kanjo-family-report"`，结构校验不过 → 400。
  - 隐私兜底：payload 键或值出现邮箱正则模式（`[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}`）、`/Users/`、`/home/` 或 `sessions_detail`、`account` 等禁用键一律 400 拒收（模型名带 `@` 如 `claude-x@20240620` 正常放行）。
  - 限流：每个令牌的每台电脑（device.id）每分钟最多 1 次，同一令牌合计每分钟最多 10 次，超了 429。
  - 成功 → 200 `{"status":"ok","received_at":...}`。
- **面板** `GET /`：中文界面，服务端渲染一页 HTML，不引前端框架。
  1. 顶部：计费周期状态徽章（如 `本周期 11/09 – 12/08 · 剩余 29 天`）；若尚未设置计费周期起始日，展示提示 Banner 引导管理员配置并回退至自然月。若启用了 Antigravity 追踪，展示 Google AI Ultra 额度池——各成员最近一次上报的 Antigravity 周窗口已用百分比和重置时间（共享池不一致时并列显示，不猜）。
  2. 每个成员一张卡：本周期 token/折算金额、上周期 token/环比变化（%）、距离下次重置的剩余天数，按模型列前 5（统计周期内聚合），最近一次上报时间（超过 24 小时标「未更新」），展示成员上报的 scope 统计范围；同时**自动展示非 Antigravity 成员的实时额度窗口（`quota_windows`，如 Claude Code / Codex / Copilot / Grok / Qwen 等 5 小时/周窗口）与订阅档位（`plans`）**，与可选的 Antigravity 共享额度池并行呈现。
  3. 本周期「谁用掉了额度池」：按 Antigravity（Google 模型）本周期 token 排名，显示额度池消耗占比。
  4. 近 30 天按人分色的每日柱状图（SVG 手写）。
  - 所有聚合均已按 `tracking_start` 严格过滤（早于该日期的数据全部排除）。
  - 金额旁注明「按公开 API 价格折算，不是实际支出」。
- **测试**：`family-server/tests/`，标准库 unittest：令牌哈希、401/400/429/200、隐私兜底、历史清理、面板渲染、纯 Python RSA JWT 验签矩阵、会话管理、CSRF 与安全头。
- **验收**：
  - 本机 `cd family-server && python3 -m unittest -v` 全部通过。
  - 部署后：`curl https://usage.example.com/healthz` = 200；`/` 未登录跳转 `/login`；使用白名单 Google 账号登录后正常查看面板。
  - 上报接口通过临时令牌 POST fixture 报文，面板更新；作废后拒绝。

## 4. Kanjo 端（第二批）

- **CLI**
  - `kanjo accounts [--json]`：查看本机检测到的 Antigravity Google 账号用量（消息数、Token 统计、首次/最后活跃时间、未知账号用量）。仅在本地输出，不走网络。
  - `kanjo export --family-report`：输出第 2 节的文档。支持 `--account EMAIL`（可重复）过滤 Antigravity 账号，以及 `--agents SPEC`（如 `all`、`all,-antigravity`、`claude,codex`）临时覆盖要统计的 agent 范围。
  - `kanjo report-family --url URL`：生成报文并 POST。令牌从环境变量 `KANJO_FAMILY_TOKEN` 读，**不走命令行参数**（避免出现在进程列表里）。支持 `--account EMAIL`（可重复）与 `--agents SPEC`（覆盖 `family.agents` 并同步写入缓存指纹）。输出一行 JSON 状态（`sent` / `error` + message）。只用标准库 `urllib`，超时 30 秒，失败不重试（由 App 调度）。
- **统计范围与排除语法（CLI / 安装脚本 / 配置文件）**：
  - 在 `attribution.toml` 中配置 `[family] agents = ["all", "-antigravity"]`（或 `kanjo config set family.agents "all,-antigravity"`）；未显式配置的老配置文件保持向后兼容（默认 `["antigravity"]`）。
  - 支持 `all`、`all,-<agent>` 排除语法（例如 `all,-antigravity` 表示上报除 Antigravity 外的全部 agent），以及全部 31 个 Kanjo agent 的任意显式逗号列表（如 `claude,codex,trae,qoder_ide`）。
  - Linux 安装脚本 `scripts/install-family-linux.sh` 全新安装默认上报 `all`（交互式选项 `[1]` 为「全部 agent（默认）」，非交互模式下未传 `--agents` 且 `report.env` 无既有配置时也默认为 `all`）；重复运行时自动保留已保存的 `KANJO_FAMILY_AGENTS`，并始终优先采用显式 `--agents SPEC`（仅在纯 Antigravity 范围时提示 `~/.gemini` 缺失）。
  - Windows 安装脚本 `scripts/install-family-windows.ps1` 与 Linux 保持一致：全新安装默认上报 `all`（交互式选项 `[1]` 为「全部 agent（默认）」），并支持显式 `-Agents "..."` 覆盖写入计划任务与首次上报。
- **账号过滤配置（多人共享 Ultra 账号场景）**：
  - 在 `attribution.toml` 中配置：
    ```toml
    [family]
    accounts = ["someone@gmail.com"]
    ```
    或通过 CLI 命令 `kanjo config set family.accounts "someone@gmail.com"` 设置。
  - 当设置了账号过滤时：
    - 仅上报归属于所选账号的 Antigravity 消息，未知账号及其他账号的消息被严格排除。
    - 其他 agent（若 `family.agents` 包含）不受影响。
    - 若当前签到的 Antigravity 账号不在过滤列表中，报文中的 `quota_windows.antigravity` 将被省略，避免描述错误的配额池。
    - 报文中的 `scope.accounts_filter` 仅记录过滤账号数量（整数或 null），邮箱明文绝不上报。
- **App 设置**：在「发布到网站」那节后面加「家庭用量」：
  - 开关（默认关）
  - 服务器地址（默认空）
  - 令牌：存 **macOS 钥匙串**，不存 UserDefaults；界面上只显示「已设置 / 未设置」和「更换」
  - 显示名（可选）
  - 统计范围（Mac 与 Windows 桌面端完全一致）：
    - 新用户首次将「启用家庭用量上报」开关从关切到开且 `family.agents` 尚未显式配置时，自动持久化写入 `all`（全部 agent）；已开启或已显式配置过的老用户保持原配置不变。
    - 提供 4 项选择器：`全部 agent`（`all`）/ `全部 agent（不含 Antigravity）`（`all,-antigravity`）/ `仅 Antigravity`（`antigravity`）/ `自定义选择…`。
    - 选择「自定义选择…」后显示双列复选框清单：默认精简展示本机检测到的 agent ∪ 已配置显式 agent ∪ 核心 8 个 agent，下方提供「显示全部 31 个 agent / 收起其他 agent」展开按钮，覆盖全部 31 个 Kanjo 支持的 agent（含 Qoder、Trae、Trae CN、WorkBuddy、CodeBuddy、Kimi Code、ZCode、Devin、Pi 等）及各自品牌色点，勾选即时持久化并禁止取消最后一个已选 agent。
    - 自定起始日期选择器放入「高级」折叠面板中，并附说明「通常不需要设置；周期由家庭管理员在面板上设定」。
  - 状态行：上次上报时间或错误信息；「立即上报」按钮
  - 一句说明：会上报哪些数字、不会上报项目名和路径
- **调度**：每次刷新完成后，开关打开且距上次成功超过 15 分钟才上报；后台 QoS；同一时间只跑一个；失败后至少等 30 分钟再自动重试；`no_network` 时不上报。逻辑写成 KanjoCore 纯函数 + 测试（参照 PublishSchedule）。
- **验收**：用临时设置域 + 临时令牌端到端跑一次（同发布功能的隔离测试做法）；关掉开关后不再上报；报文里搜不到 `/Users`、`@`、项目名。

## 5. 需要你确认 / 提供

1. 成员名单（名字即可，我在服务器上生成令牌后私下发给每个人）。
2. 面板语言只做中文可以吗？
3. 历史保留 90 天够不够？
