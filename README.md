<a name="english"></a>
<h1 align="center"><img src="ui/Resources/Kanjo-icon-256.png" width="40" align="absmiddle" alt=""> Kanjo 勘定</h1>

<p align="center">
  <strong>What did it cost to build this repo?</strong><br>
  Kanjo reads local logs from 30+ coding agents, including Claude Code and Codex, to show API costs by Git repository.
</p>

<p align="center">
  <a href="https://github.com/mammut001/kanjo/releases/latest"><strong>Download macOS / Windows</strong></a> ·
  <a href="https://apps.apple.com/app/id6845208563">iPhone</a> ·
  <a href="#cli">CLI</a> ·
  <a href="#supported-agents">Supported agents</a> ·
  <a href="#中文">简体中文</a>
</p>

<p align="center">
  <img src="docs/screenshots/hero.png" width="100%" alt="Kanjo on Mac, from the project map to PocketTimer’s cost by agent"><br>
  <sub>Sample data · Costs show what the tokens would cost at public API rates. Your subscription bill may differ. <a href="ui/fixtures/sample.json">Sample report</a></sub>
</p>

## Where did the $275.99 go?

In the sample above, **PocketTimer accounts for $139.98 of $275.99** across eight projects. Open its tile and you can see that Claude Code accounts for $120.22 across 25 of the project's 49 sessions.

| Question | Where to look |
| --- | --- |
| Which change drove the spike? | Open a project and check the daily chart, branches and individual sessions. |
| How many tokens came from cache? | Compare cache reads and writes with input and output tokens in the project breakdown. |
| How much of my plan have I used? | Switch to **Agents** for quota windows and reset times. Under **Projects**, scroll past the repo list to compare plan fees with API costs. |

**[New in v0.6.27](CHANGELOG.md#0627---2026-12-28)** · A Subscriptions page on iPhone, a welcome window and optional WSL logs on Windows, a Windows panel that opens on systems with a decimal comma, faster refreshes, and many fixes to totals and disk clean

## Install

**macOS 13+** · Install with [Homebrew](https://brew.sh):

```sh
brew install --cask mammut001/kanjo/kanjo
```

| Platform | Get started |
| --- | --- |
| [Mac](https://github.com/mammut001/kanjo/releases/latest) | Open the universal DMG and drag Kanjo to Applications. The app includes the CLI and needs Python 3.9+. |
| [Windows](https://github.com/mammut001/kanjo/releases/latest) | Choose the x64 or Arm64 installer. Python is bundled. The installer is unsigned, so SmartScreen may warn. |
| [iPhone](https://apps.apple.com/app/id6845208563) | Enable iCloud sync on your Mac and use the same Apple Account on your iPhone. |

<details>
<summary>Installer filenames, permissions and upgrades</summary>

Upgrade later with `brew upgrade --cask kanjo`. Or download `Kanjo-<version>-macos.dmg` from [Releases](https://github.com/mammut001/kanjo/releases/latest), open the DMG, drag `Kanjo.app` to Applications, then open the app. One universal build runs on both Apple silicon and Intel Macs (macOS 13 or later). Releases from v0.5.0 on are signed with a Developer ID and notarized by Apple, so they open without a Gatekeeper warning. The CLI is included: no separate CLI installation is needed. Python 3.9+ via Apple’s Xcode Command Line Tools is required; the app offers to open Apple’s installer when the tools are missing. It will ask once for access to the folders that hold your repos, because attribution reads `.git` files there.

**iPhone:** install [Kanjo from the App Store](https://apps.apple.com/app/id6845208563), then turn on iCloud sync in Kanjo for Mac (same Apple Account).

**Windows:** download `KanjoApp-win-x64-Setup.exe` from [Releases](https://github.com/mammut001/kanjo/releases/latest) (Arm64: `KanjoApp-win-arm64-Setup.exe`) and run it — per user, no admin, Python bundled; unsigned, so SmartScreen may warn (**More info → Run anyway**). See [windows/README.md](windows/README.md). [Code signing policy](CODE_SIGNING_POLICY.md).

</details>

### CLI

```bash
git clone https://github.com/mammut001/kanjo.git
cd kanjo && ./install.sh
```

This installs `kanjo` for terminal use; the app already includes its own CLI. Python 3.9+ and the standard library only.

The CLI also runs on Windows (Python 3.9+): agent logs are read from `%USERPROFILE%\.claude`, `%USERPROFILE%\.codex`, `%APPDATA%` and `%LOCALAPPDATA%`, and `kanjo disk clean` moves files to the Recycle Bin. Agents that run in WSL are counted too after `kanjo config set wsl.enabled true` ([details](cli/README.md#agents-in-wsl-windows)); the tray app has a switch for it in Settings → Data.

```bash
kanjo usage       # htop-style full-screen terminal UI (or `kanjo top`)
kanjo doctor      # which logs were found
kanjo projects    # table of repos by cost
kanjo export      # the full JSON the app renders
kanjo export --public-summary  # public high-level summary JSON
```

<details>
<summary><strong>Terminal controls, live quotas and account switching</strong></summary>

`kanjo usage` (or `kanjo top`) provides an htop-style live terminal dashboard:
- Quota meters for active subscription windows (weekly, 5-hour, extra windows); subscriptions with no live quota data show an explicit `quota — (no live data)` row instead of a blank meter
- Antigravity Google account attribution breakdown
- Interactive scrollable tables for Projects (with 8-week heat strip), Models, Agents, Days, and Accounts (email, window tokens/cost, messages, last seen, saved login, current marker)
- Filter by name (`/`), switch views (`Tab` or `p`/`m`/`a`/`d`/`g`), switch ranges (`1`-`6` or `←`/`→`), project details (`Enter`)
- Mouse support like htop: click a range tab, an F-key in the bottom bar, a table row (a second click on the selected row opens it) or a column header to sort (click again to flip the direction); the wheel scrolls the table by three rows. `--no-mouse` turns it off so the terminal can select text as usual
- On macOS, `Enter` on an Antigravity account with a saved login (view `Accounts`) asks for confirmation and switches the Antigravity CLI login in the background; the result is shown in a temporary status line and running `agy` sessions keep the old account until restarted
- English and Simplified Chinese UI (`--lang auto|en|zh`, default `auto`: the macOS app language, then `LC_ALL`/`LC_MESSAGES`/`LANG`); compact token counts use 万/亿 in Chinese, and dates read `10月14日 00:00` (`今天 13:00` for today)
- Pure Python standard library only, 256-color / truecolor with monochrome/ASCII fallback (`--ascii`, `--no-color`, `--once`); static snapshots show the top 15 projects with no selection highlight or F-key bar

</details>

## Explore Kanjo

Switch between the project map and the agent list to see the same usage from both sides. Hover over an agent to inspect models, response speed and quota resets.

<p align="center">
  <img src="docs/screenshots/overview-light.png" width="46%" alt="Projects in light mode with eight weeks of activity">
  <img src="docs/screenshots/agents-dark.png" width="46%" alt="Agents in dark mode with quota reset times">
</p>

### Windows tray app

Kanjo for Windows is a native tray app with the same pages, hover cards, share image and background refresh as the Mac app, and the Python CLI bundled. See [Install](#install).

<p align="center">
  <img src="docs/screenshots/windows-overview-dark.png" width="31%" alt="Kanjo for Windows: overview">
  <img src="docs/screenshots/windows-agents-dark.png" width="31%" alt="Kanjo for Windows: agents and quotas">
  <img src="docs/screenshots/windows-project-dark.png" width="31%" alt="Kanjo for Windows: project detail">
</p>

<details>
<summary><strong>Project details and time ranges</strong></summary>

- **A treemap of your repos by cost.** One glance tells you where the money went. Hover a tile for its per-agent cost and tokens.
- **Total cost and this week's tokens** (since Monday) at the top, with the date span, project, session and token counts below.
- **An 8-week burn strip per repo**, colored by agent, plus dots for the agents that worked on it.
- **Time ranges**: all time, Today, 7 days, 30 days, last week, *since your last quota reset*, *this billing cycle*, or any start and end date you pick (the calendar button; both days count).
- **By model**: tokens and cost per model across all repos, and a *Not in any project* section for sessions that could not be attributed or were excluded — so the total always reconciles.
- **Hide and pin** repos you don't care about or care about most.

- **Per repo**: tokens by type (input, output, thinking, cache read/write), by agent, by model, by day, by branch, every session with how it was attributed, and the repo's share of each plan's cycle.

<p align="center">
  <img src="docs/screenshots/overview-dark.png" width="46%" alt="Projects in dark mode">
  <img src="docs/screenshots/detail-light.png" width="46%" alt="PocketTimer token and model breakdown">
</p>

</details>

<details>
<summary><strong>Subscriptions, quotas and network access</strong></summary>

- **Subscription value for all agents.** Your plan's flat fee next to what this billing cycle's work would have cost on API billing, and the multiplier. Shows the top 3 rows with a "Show N more" toggle; drag rows to choose which 3 stay on top. Detected automatically for Claude, Codex, Grok and Antigravity, or set manually in Settings for any agent — **Remove** hides detected plans permanently (even across restarts), while **Reset** reverts manual overrides to auto-detection, and Antigravity accounts can be cleared individually.
- **Quota on hover.** Hover a plan to see its 5-hour and weekly windows: how much is used and when each one resets (Antigravity also shows its Claude/GPT windows; Command Code has no quota bar).
- **Standalone quota fetching.** Kanjo reads local agent logs and fetches quota itself with your local credentials (Antigravity via its local language server on 127.0.0.1, ChatGPT, Claude and Grok). Read-only, credentials stay in memory, nothing is uploaded, and `KANJO_NO_NETWORK=1` (or `no_network = true` in config) turns off all network requests. Offline, Kanjo falls back to its own local quota cache.
- **Weekly price check.** About once a week Kanjo downloads OpenRouter's public model list (`openrouter.ai/api/v1/models`) and uses those prices over the ones it ships, so new models and price changes arrive without an app update. To set a price yourself, put it in `~/.config/kanjo/pricing_overrides.json`; yours always wins ([details](cli/README.md)). It is a plain download: no key, no account and nothing about your usage is sent. If it fails, the last good prices stay in use. `KANJO_NO_NETWORK=1` turns it off with everything else; `price_refresh = false` in the config turns off only this.

<p align="center">
  <img src="docs/screenshots/quota-hover-claude.png" width="46%" alt="Quota card on hover: Claude Max 5-hour and weekly windows">
  <img src="docs/screenshots/quota-hover-antigravity.png" width="46%" alt="Quota card on hover: Google AI Ultra with Gemini and Claude/GPT windows">
</p>

- **One row per agent** (toggle *Projects / Agents* at the top of the panel): tokens, cost, value multiplier and a tank for each quota window, showing what is left and when it resets.
- **Hover or click an agent** for its token breakdown, output speed, time to first token, models and where the money went. Antigravity also shows each Google account's share.

</details>

<details>
<summary><strong>Share a usage card</strong></summary>

- **One click copies a share card** (the photo button in the panel footer): total cost, your projects as a mosaic, each agent with tokens, cost and value multiplier, and input / output / cache totals for the selected range. Paste it into a chat or a post. Mac and Windows render the same card.
- **Yearly recap** (the chart button next to it): tokens used this year split into input, output and cache, the API-price estimate, your top projects, a bar per month, your busiest day, your most used agent and cache hit. Pick a year or any two dates and one of three styles: dark, light or a till receipt. Untick a project and it counts nowhere; mask names to show Project A, B, C instead. Copy the image or save it as a PNG. Mac and Windows.

<p align="center">
  <img src="docs/screenshots/share.png" width="640" alt="Share image: total, project mosaic, agents and token totals">
  <img src="docs/screenshots/recap.png" width="360" alt="Yearly recap in the receipt style, with sample data">
</p>

</details>

<details>
<summary><strong>Reclaim disk space</strong></summary>

- **How much space** each agent's logs, scratch worktrees and caches take, and what is safe to reclaim. Cleanup goes through the Trash.
- **Merged worktrees.** Finds git worktrees inside Claude Code scratch folders and `.claude/worktrees`, tells you which are already merged (squash merges too), and can clean merged, unchanged ones automatically.
- Your statistics stay in a permanent ledger, so deleting logs never deletes history.

<p align="center">
<img src="docs/screenshots/disk-light.png" width="360" alt="Disk page">
</p>

</details>

<details>
<summary><strong>Menu bar, languages and updates</strong></summary>

- **Opens instantly.** Kanjo refreshes in the background when agents write new usage, at an interval you choose (30 s, 1 min, 5 min or 10 min), and waits while the Mac is busy or in Low Power Mode. Opening the panel never waits for a refresh.
- **Menu bar in cost or tokens mode**, with compact formatting and optional range suffixes.
- **Dark by default**; Settings → General → Appearance switches to light or follows the system.
- **Languages.** English, 简体中文 and Français, with localized token units (`k`/`M`/`B`, `万`/`亿`, `k`/`M`/`Md`).
- **In-app updates** (Sparkle on macOS; the Windows app updates itself), or `brew upgrade --cask kanjo`.
- **In a terminal:** `kanjo usage` is an htop-style view of the same numbers, for Linux servers over SSH.

</details>

<details>
<summary><strong>iPhone companion and widgets</strong></summary>

[Kanjo for iPhone](https://apps.apple.com/app/id6845208563) is a free, read-only companion on the App Store: it shows the numbers your Mac works out across all time ranges (Today, 7d, 30d, Last week, Since reset, Billing cycle and All), including *Not in any project* reconciliation, sortable project session lists, long-press pin and hide, output speed & TTFT on Agents, usage share cards, a shareable year recap, and Home Screen / Lock Screen widgets, synced through your own iCloud. It needs Kanjo for Mac signed in to the same iCloud account.

<p align="center">
  <a href="docs/screenshots/ios-demo.mp4"><img src="docs/screenshots/ios-demo.gif" width="200" alt="Kanjo for iPhone: Quotas, Overview, widget order and widgets (click for the full-quality video)"></a>
</p>
<p align="center">
  <img src="docs/screenshots/ios-quotas.png" width="19%" alt="Quotas tab: every plan as a torn receipt">
  <img src="docs/screenshots/ios-overview.png" width="19%" alt="Overview: total on a receipt, year recap and subscription value, projects">
  <img src="docs/screenshots/ios-recap.png" width="19%" alt="Year recap in the receipt style, with sample data">
  <img src="docs/screenshots/ios-widget-order.png" width="19%" alt="Widget order: drag subscriptions into widget slots">
  <img src="docs/screenshots/ios-widgets.png" width="19%" alt="Quotas Board widgets, medium and large">
</p>

**Widget order.** Tap the widget button in the top bar to drag your subscriptions into the slots widgets fill from the top (Usage shows the first 3, Quotas Board the first 4, Quota (medium) the first 2), or switch one off to keep it out of widgets.

</details>

## How attribution works

A session is attributed by **what it touched**, not where it was started. Every file the agent read, wrote, or ran a command on scores a point for the repo that file lives in. One repo with 80 % or more of the points takes the whole session; otherwise the cost is split by points. Sessions that touched nothing fall back to their working directory, and sessions that cannot be placed go to an explicit *unattributed* bucket that is always shown.

A project is identified by its **git remote**, so worktrees, forks on disk, nested sub-repos without a remote and multiple clones all count as one project.

The full rules are in [ATTRIBUTION.md](ATTRIBUTION.md). The code implements them as written, and the totals reconcile on screen.

## Supported agents

<details>
<summary><strong>Agent log paths and attribution methods</strong></summary>

| Agent | Logs read | Attributed by |
|---|---|---|
| Claude Code | `~/.claude/projects/**/*.jsonl` | files touched, cwd, scratchpad path |
| Codex CLI | `~/.codex/sessions/**/*.jsonl` (and `*.jsonl.zst`), `~/.codex/archived_sessions/**` | files touched, cwd |
| Antigravity (CLI / App) | `~/.gemini/antigravity-cli/conversations/*.db`, `~/.gemini/antigravity/conversations/*.db` | files touched, workspace |
| Grok CLI | `~/.grok/sessions/**` | files touched, cwd |
| Qwen Code | `~/.qwen/chats/*.jsonl`, `~/.qwen/usage/token-usage-*.jsonl` | files touched, cwd |
| Command Code | `~/.commandcode/projects/**/*.jsonl` | files touched, cwd |
| MiniMax | `~/.minimax/sqlite.db` | files touched, workspace |
| OpenCode | `~/.local/share/opencode/opencode.db` | files touched, directory / worktree |
| Copilot CLI | `~/.copilot/session-state/**`, `~/.copilot/session-store.db` | files touched, cwd |
| Pi | `~/.pi/agent/sessions/**/*.jsonl` | files touched, cwd |
| WorkBuddy | `~/.workbuddy/projects/**/*.jsonl` | files touched, cwd |
| WorkBuddy Intl. | `~/.workbuddy-ai/projects/**/*.jsonl` | files touched, cwd |
| Grok Bot | `~/Library/Application Support/Grok Bot/sand-client-persistence/*.blob` | files touched, cwd |
| QoderWork | `~/Library/Application Support/QoderWork/data/agents.db` | files touched, cwd |
| Qoder CLI | `~/.qoder/projects/**` | files touched, cwd |
| Qoder CN | `~/.qoder-cn/projects/**` | files touched, cwd |
| ZCode | `~/.zcode/cli/db/db.sqlite` | directory |
| Kimi Code | `~/.kimi-code/sessions/**/wire.jsonl` | files touched, cwd |
| Muse Code | `~/.local/share/muse/sessions/**/session.jsonl` | files touched, cwd |
| CodeBuddy | `~/.codebuddy/projects/**/*.jsonl` | files touched, cwd |
| Qoder IDE | `~/Library/Application Support/Qoder/SharedClientCache/cache/db/local.db` | cwd |
| Hermes | `~/.hermes/state.db` | files touched, cwd |
| OpenClaw | `~/.openclaw` | files touched, cwd |
| Devin | `~/.local/share/devin/cli/sessions.db` | files touched, cwd |
| MiMo Code | `~/Library/Application Support/mimocode/data/*.db` | files touched, cwd |
| Prime Agent | `~/.prime/agent/sessions/**/*.jsonl` | files touched, cwd |
| OMP | `~/.omp/agent/sessions/**/*.jsonl` | files touched, cwd |
| DeepSeek Harness | `~/.dsh/sessions/**/*.jsonl.zstd` (legacy `~/.tokei/cache/dsh-sessions` read as fallback) | files touched, cwd |
| QwenWork | `~/.qwenworkcn/logs/sessions/**/segments/*.jsonl` | files touched, cwd |
| Trae | `~/Library/Application Support/Trae/logs/*/window*/renderer.log` | repo bound to the session |
| Trae CN | `~/Library/Application Support/Trae CN/logs/*/window*/renderer.log` | repo bound to the session |

On Windows, `~` is `%USERPROFILE%` and `~/Library/Application Support` is `%APPDATA%`. Devin, Muse Code and MiMo Code are read from `%LOCALAPPDATA%`, MiMo Code also from `~/.local/share`.

Antigravity sessions are detected automatically from both `~/.gemini/antigravity-cli` and `~/.gemini/antigravity` (Antigravity 2.0 app). MiniMax and OpenCode shared sessions are identified and counted only once. Everything runs locally. Nothing is uploaded. Kanjo reads token counts, paths and timestamps; it never stores conversation text.

**Credits.** Qoder and WorkBuddy report a credit charge next to their token counts; Trae keeps its session database encrypted, so no token counts are readable and Kanjo bills it from the credits balance the app writes to its log. All three carry a `credits` figure per session, project and total; the API-equivalent cost stays 0 where no tokens are visible.

</details>

## Guides

<details>
<summary><strong>Publish a usage summary</strong></summary>

### Publish usage to a website (optional)

Kanjo can periodically summarize your AI token usage and publish it to a website or resume git repository:

- **Disabled by default**: This feature is entirely optional and opt-in.
- **Privacy-safe**: Only publishes aggregate token numbers, API-equivalent costs, breakdowns by provider, agent, and top models, and the names of the models used, across all-time, monthly, and weekly periods. It **never** includes project names, git remotes, file paths, branch names, session IDs, conversation titles, or account emails.
- **Automated**: The menu bar app can publish on a daily, weekly, or monthly schedule, or on demand via Settings.
- **CLI usage**:
  ```bash
  kanjo publish-usage --repo /path/to/website-repo [--file src/data/token-usage.json] [--branch main]
  ```

</details>

<details>
<summary><strong>Family reporting and self-hosting</strong></summary>

### Family usage reporting (optional)

Family usage reporting is an **optional, self-hosted feature (disabled by default)** that requires a server deployed by you or a family member. It allows members of a shared AI plan (such as Google AI Ultra) to pool aggregate usage numbers and quota windows onto a private dashboard so the plan manager can see how much of the pool was used and by whom.

#### Joining a family

If someone in your family has already deployed a server, ask them for the **server address** (e.g. `https://usage.example.com`) and your **personal report token**. Each member gets their own token; the manager can revoke it at any time.

| Your computer | What to do |
|---|---|
| Mac with Apple silicon (M1 or later) | Download `Kanjo-<version>-macos.dmg` from [Releases](https://github.com/mammut001/kanjo/releases/latest) and install it as above. |
| Mac with Intel | The same DMG: it is a universal build. |
| Windows (no admin rights needed) | Run in PowerShell:<br>`powershell -ExecutionPolicy Bypass -NoProfile -Command '$f=Join-Path $env:TEMP kanjo-family.ps1; irm https://github.com/mammut001/kanjo/releases/latest/download/install-family-windows.ps1 -OutFile $f; & $f -Server https://<your-family-server>'`<br>*(Check company IT policy before running on work computers; to uninstall, run the script with `-Uninstall`)* |
| Linux (reporting only, no root needed) | Run in a terminal as the user who runs Antigravity:<br>`bash <(curl -fsSL https://raw.githubusercontent.com/mammut001/kanjo/main/scripts/install-family-linux.sh) --server https://<your-family-server>`<br>*(It asks for the token with hidden input, reports every 30 minutes via cron or a systemd user timer, and sends a first report. Needs Python 3.9+. To uninstall, run it again with `--uninstall`)* |

1. On Mac: Open Kanjo → Settings → **Family usage**, turn it on, choose **Join a family**, enter the server URL, and paste the token. It is stored securely in the macOS Keychain.
2. That's it. Kanjo reports after its normal refreshes, at most every 15 minutes; **Report now** sends one immediately.

What is sent: daily, weekly and monthly token totals, API-equivalent cost, model names, and Antigravity quota percentages and reset times. By default only Antigravity usage is included. What is never sent: project names, file paths, git remotes, conversation titles or content, account emails.

#### Hosting a family server

If you manage a shared plan and want to host your own server:

1. Follow the **[family-server Deployment Guide](family-server/DEPLOY.md)**. You will need a Linux VPS with Docker, a domain on Cloudflare, and a Firebase project with Google sign-in enabled.
2. The manager signs in to the dashboard with Google (restricted to allowlisted admin emails), sets the billing-cycle renewal anchor under **Settings**, and creates or revokes member tokens on the server:
   ```bash
   docker exec family-app python -m family_server member add "<name>"     # prints the token once
   docker exec family-app python -m family_server member revoke "<name>"
   ```
3. Managers who also want to report their own Mac's usage can switch to "Join a family" in Kanjo settings and enter their own token.

**Details**

- **Disabled by default**: Completely opt-in. No built-in default server address.
- **Privacy-safe**: Shares only high-level token counts (all-time, monthly, weekly, daily), subscription plan labels, and quota window reset times. Never includes project names, paths, conversation titles, or account emails.
- **Secure**: Authentication token is stored in the macOS Keychain and never passed via command-line arguments.
- **Automated**: Automatically scheduled after refreshes when enabled, or triggerable on demand in Settings.
- **Configurable scope**: Restrict family reports to specific agents (default: `antigravity`) or since a start date:
  ```bash
  # Count only from a specific date (local midnight or ISO datetime)
  kanjo config set family.since 2026-11-09

  # Count only specific agents (default: antigravity, or "all" for every agent)
  kanjo config set family.agents "antigravity,codex"
  kanjo config set family.agents all

  # Inspect or reset scope
  kanjo config get family.since
  kanjo config unset family.since
  kanjo config get family.agents
  kanjo config unset family.agents
  ```
- **CLI usage**:
  ```bash
  # Generate report payload JSON
  kanjo export --family-report [--member-label "Alice (MacBook)"]

  # Send report to family server (token passed via environment only)
  KANJO_FAMILY_TOKEN="<token>" kanjo report-family --url https://usage.example.com [--member-label "Alice (MacBook)"]
  ```

</details>

<details>
<summary><strong>Run from source, sign releases and enable iCloud</strong></summary>

### From source

```bash
cd ui && swift run Kanjo
```

Running from source uses the `cli/` directory next to it automatically.

### Build a notarized release

Release builds can be notarized with Apple’s notary service.

1. Store credentials once in your macOS keychain (generate an app-specific password at [appleid.apple.com](https://appleid.apple.com)):
   ```bash
   xcrun notarytool store-credentials kanjo-notary --apple-id <your-apple-id> --team-id Z5D5N7CU6L
   ```
2. Build, sign, and notarize:
   ```bash
   cd ui && KANJO_NOTARY_PROFILE=kanjo-notary ./package.sh
   # or pass --notarize (defaults to profile 'kanjo-notary'):
   cd ui && ./package.sh --notarize
   ```
This submits the app zip to Apple, staples the ticket to `Kanjo.app`, rebuilds the zip and DMG, signs the DMG, notarizes the DMG, and staples it.

### Publish a macOS update

Mac users update with one click inside the app: Kanjo bundles [Sparkle 2](https://sparkle-project.org)
and reads an appcast from GitHub Releases.

One-time setup on the release machine:

```bash
# EdDSA signing key; the private key stays in the login keychain under account "kanjo"
ui/.build/artifacts/sparkle/Sparkle/bin/generate_keys --account kanjo
# paste the printed public key into ui/Resources/sparkle-public-ed-key.txt
```

Until that file holds a real key, local builds simply ship without the `SU` keys (no updater) and
`./package.sh --notarize` refuses to run.

Every release:

```bash
cd ui && ./package.sh --notarize          # build/Kanjo-<ver>-macos.zip, notarized and stapled
cd .. && ./scripts/make-appcast.sh 0.6.0  # build/appcast.xml, signed with sign_update --account kanjo
gh release create v0.6.0 \
  ui/build/Kanjo-0.6.0-macos.zip ui/build/appcast.xml ui/build/Kanjo-0.6.0-macos.dmg \
  --title "Kanjo 0.6.0" --notes "..."
```

Upload `appcast.xml` as a release asset next to the zip: `SUFeedURL` is
`https://github.com/mammut001/kanjo/releases/latest/download/appcast.xml`, so the newest release's
feed is what installed copies read. `CFBundleVersion` is derived from the version
(`major * 10000 + minor * 100 + patch`, e.g. `0.6.0` → `600`) and must keep increasing.
The update shows up as a row at the top of the menu-bar popover ("Kanjo X is available — Update");
clicking it opens Sparkle's window, and Install installs and relaunches the app.

### Building with iCloud sync

Pass the Developer ID provisioning profile that contains the `iCloud.com.lanshuagent.kanjo` container:

```bash
cd ui
KANJO_PROVISION_PROFILE=~/Downloads/Kanjo_macOS_Developer_ID.provisionprofile \
  KANJO_NOTARY_PROFILE=kanjo-notary ./package.sh
```

`--profile <path>` works too, and `Resources/Kanjo.provisionprofile` is picked up automatically when present.
The profile is embedded in `Kanjo.app` and the main executable is signed with the iCloud entitlements.
Without a profile the build is unchanged (no entitlements, sync stays off). Profiles are ignored by git.

</details>

<details>
<summary><strong>Configuration</strong></summary>

## Configuration

Optional, at `~/.config/kanjo/attribution.toml` (Windows: `%APPDATA%\kanjo\attribution.toml`):

```toml
dominant_threshold = 0.8
exclude = ["/Users/me/scratch"]

[aliases]
"github.com/me/app" = ["github.com/me/app-fork", "/Users/me/old-app"]

[overrides]
"/Users/me/experiments/app-" = "github.com/me/app"

[quota_windows.claude]
weekly_reset = "tue 05:00"
# or: weekly_resets_at = "2026-10-27T10:00:00Z"
weekly_window_hours = 168
```

Quota reset times are fetched by Kanjo from the provider (Claude, Codex, Grok, Antigravity), falling back to Kanjo's own local cache when offline, and can be set by hand in Settings or as above.

</details>

<details>
<summary><strong>Repository layout and pricing data</strong></summary>

## Repository layout

```
ATTRIBUTION.md   attribution rules (normative)
CONTRACT.md      JSON format between CLI and app (the only interface)
cli/             Python CLI: parsers, attribution, pricing, export
ui/              SwiftUI menu bar app (SwiftPM; KanjoCore library + Kanjo executable)
windows/         Windows tray app (Avalonia / .NET; Kanjo.Core + Kanjo.App)
ios/             iPhone companion app
family-server/   optional self-hosted family usage server
docs/screenshots README screenshots, rendered from ui/fixtures/sample.json
```

The CLI and the apps are developed independently and meet only at the JSON in [CONTRACT.md](CONTRACT.md). Prices follow OpenRouter's public model list, checked weekly, with Tokei's `pricing.json` (MIT) as the shipped table; models missing from the table are priced by their closest known relative and marked *estimated*.

</details>

## Kanjo and Tokei

[Tokei](https://github.com/cclank/tokei) (時計, clock) watches your quotas and daily usage across 30+ tools. Kanjo (勘定, the bill) asks a different question: the total bill of one repo. They read the same logs and share a price table, nothing else; Kanjo fetches quotas itself and does not need Tokei installed. Use both.

Parsers for workbuddy, workbuddy_ai, grok_bot, qoderwork, qodercli, qodercli_cn, zcode, kimicode, musecode, codebuddy, qoder_ide, hermes, openclaw, devin, mimocode, prime_agent, omp, deepseek_harness, and qwenwork are adapted from Tokei (MIT, github.com/cclank/tokei). Full notices for Tokei and the bundled components are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## License

[MIT](LICENSE).

---

<a name="中文"></a>
<h1 align="center"><img src="ui/Resources/Kanjo-icon-256.png" width="40" align="absmiddle" alt=""> Kanjo 勘定</h1>

<p align="center">
  <strong>一个项目，用了好几个 AI 编程工具，加起来花了多少？</strong><br>
  Kanjo 读取本机日志，把 Claude Code、Codex 等 30 多种工具的用量按 Git 仓库汇总。
</p>

<p align="center">
  <a href="https://github.com/mammut001/kanjo/releases/latest"><strong>下载 macOS / Windows</strong></a> ·
  <a href="https://apps.apple.com/app/id6845208563">iPhone</a> ·
  <a href="#终端">CLI</a> ·
  <a href="#支持的工具">支持的工具</a> ·
  <a href="#english">English</a>
</p>

<p align="center">
  <img src="docs/screenshots/hero-zh.png" width="100%" alt="从项目总览进入 PocketTimer，查看每个 Agent 的用量和费用"><br>
  <sub>示例数据 · 金额按公开 API 单价折算，实际订阅支出以账单为准。 <a href="ui/fixtures/sample.json">示例数据源</a></sub>
</p>

## 这 275.99 美元花在哪了？

上图的 8 个项目合计 **275.99 美元**，其中 **PocketTimer 占了 139.98 美元**。点开最大的色块，就能看到这个项目的 49 次会话中，Claude Code 占了 25 次，折合 120.22 美元。

| 想查什么 | 去哪里看 |
| --- | --- |
| 哪次改动让用量突然增加了？ | 打开项目详情，按天查看用量，再看分支和会话记录。 |
| 有多少 token 命中了缓存？ | 在项目详情中对照输入、输出、缓存读取和写入量。 |
| 订阅用得值吗？ | 在项目列表下方对比月费和 API 等价成本。切到「Agent」查看额度用量和重置时间。 |

**[v0.6.21 更新](CHANGELOG.md#0621---2026-12-15)** · 彻底移除对 Tokei 的运行时依赖：额度由 Kanjo 自己抓取并回退到自己的本地缓存（`source: "cache"`），DeepSeek Harness 直接读取原始 zstd 会话；同时修复套餐缓存过期、导出缓存过期和家庭报告额度过滤等问题。

### 安装

**macOS 13+** · 用 [Homebrew](https://brew.sh) 安装：

```sh
brew install --cask mammut001/kanjo/kanjo
```

| 平台 | 安装方式 |
| --- | --- |
| [Mac](https://github.com/mammut001/kanjo/releases/latest) | 打开通用版 DMG，把 Kanjo 拖到「应用程序」。已内置 CLI，需要 Python 3.9+。 |
| [Windows](https://github.com/mammut001/kanjo/releases/latest) | 选择 x64 或 Arm64 安装包，已内置 Python。安装包尚未签名，可能出现 SmartScreen 提示。 |
| [iPhone](https://apps.apple.com/app/id6845208563) | 在 Mac 端打开 iCloud 同步，两台设备使用同一个 Apple 账户。 |

<details>
<summary>安装包名称、权限与升级说明</summary>

以后用 `brew upgrade --cask kanjo` 升级。也可以从 [Releases](https://github.com/mammut001/kanjo/releases/latest) 下载 `Kanjo-<版本>-macos.dmg`，打开 DMG，把 `Kanjo.app` 拖进「应用程序」，再打开应用。同一个安装包同时支持 Apple 芯片和 Intel 芯片的 Mac（macOS 13 及以上）。从 v0.5.0 起，发布包使用 Developer ID 签名并经过 Apple 公证，打开时不会被系统拦截。CLI 已内置，无需另外安装。需要 Xcode Command Line Tools 提供的 Python 3.9+；缺少工具时，应用可打开 Apple 安装对话框。首次运行可能请求访问仓库文件夹。

**iPhone：** 从 [App Store 安装 Kanjo](https://apps.apple.com/app/id6845208563)，然后在 Mac 版 Kanjo 里打开 iCloud 同步（两台设备登录同一个 Apple 账户）。iPhone 版免费、只读，支持全部时间范围、项目会话明细、长按置顶/隐藏、分享卡片与主屏/锁屏小组件。顶栏的小组件按钮可以拖动订阅，决定它们在小组件里的位置，也可以关掉不想显示的订阅。

**Windows：** 从 [Releases](https://github.com/mammut001/kanjo/releases/latest) 下载 `KanjoApp-win-x64-Setup.exe`（Arm64 用 `KanjoApp-win-arm64-Setup.exe`）运行即可——按用户安装、不需要管理员权限、Python 已内置；安装包没有代码签名，SmartScreen 可能提示，点「更多信息 → 仍要运行」。详见 [windows/README.md](windows/README.md)。[代码签名政策（Code signing policy）](CODE_SIGNING_POLICY.md)。

</details>

### 终端

```bash
git clone https://github.com/mammut001/kanjo.git
cd kanjo && ./install.sh
```

```bash
kanjo usage       # 类似 htop 的全终端交互看板（别名 `kanjo top`）
kanjo doctor      # 查看发现了哪些日志
kanjo projects    # 按花费排序的仓库表格
kanjo export      # 导出完整 JSON 数据
```

<details>
<summary><strong>终端快捷键、额度和账号切换</strong></summary>

`kanjo usage`（或 `kanjo top`）提供了类似 htop 的全屏终端仪表盘：
- 订阅额度仪表条（周额度、5 小时额度及各 agent 额外窗口，按占用比例实时变色）；没有实时额度数据的订阅会明确显示 `额度 — （暂无实时数据）`，而不是留空
- Antigravity 账号归属统计与当前登录账号高亮
- 交互式表格：Projects（含 8 周燃烧热力条）、Models、Agents、Days、Accounts（邮箱、当前窗口 token/花费、消息数、最后活跃、是否已保存登录、当前账号标记）
- 键盘导航：`/` 搜索过滤、`Tab` 或 `p`/`m`/`a`/`d`/`g` 切换视图、`1`-`6` 切换时间范围、`Enter` 查看项目详情
- 鼠标操作（类似 htop）：点击范围标签、底部 F 键、表格行（再点一次选中的行即打开）或表头排序（再点一次反向）；滚轮上下滚动表格三行。`--no-mouse` 可关闭鼠标，方便终端自行选中复制文本
- macOS 上，在 `Accounts` 视图对已保存登录的账号按 `Enter`，确认后会在后台切换 Antigravity CLI 登录，结果在状态行短暂显示；正在运行的 `agy` 会话在重启前仍使用旧账号
- 中英文界面（`--lang auto|en|zh`，默认 `auto`：优先读取 macOS App 语言，其次 `LC_ALL`/`LC_MESSAGES`/`LANG`）；中文紧凑 token 使用万/亿，日期写作 `10月14日 00:00`（今天则写 `今天 13:00`）
- 仅依赖 Python 标准库，支持 256 色/真彩色与 `--once` / `--ascii` / `--no-color` 静态输出；静态快照只显示前 15 个项目，没有选中高亮和 F 键栏

CLI 现在也能在 Windows 上运行（Python 3.9+）：日志从 `%USERPROFILE%\.claude`、`%USERPROFILE%\.codex`、`%APPDATA%`、`%LOCALAPPDATA%` 读取，`kanjo disk clean` 会移到回收站。执行 `kanjo config set wsl.enabled true` 后也统计 WSL 里的工具（[说明](cli/README.md#agents-in-wsl-windows)），托盘应用的开关在“设置 → 数据”。

</details>

### 功能

<p align="center">
  <img src="docs/screenshots/overview-dark-zh.png" width="46%" alt="项目总览和近八周用量">
  <img src="docs/screenshots/agents-dark-zh.png" width="46%" alt="按 Agent 查看用量和额度">
</p>

#### Windows 托盘应用

原生托盘应用，页面、悬停卡片、分享图和后台刷新与 Mac 版一致，内置 Python CLI。安装方法见上方「安装」。

<p align="center">
  <img src="docs/screenshots/windows-overview-dark.png" width="31%" alt="Windows 版总览">
  <img src="docs/screenshots/windows-agents-dark.png" width="31%" alt="Windows 版 Agent 与额度">
  <img src="docs/screenshots/windows-project-dark.png" width="31%" alt="Windows 版项目详情">
</p>

<details>
<summary><strong>项目、时间范围与会话明细</strong></summary>

- **按花费的 treemap**：一眼看出钱去哪了。悬停色块可看各 agent 的花费和 token。
- **总花费与本周 token**（从周一算起），下方是日期范围、项目数、会话数和 token 总量。
- **每个 repo 一条 8 周燃烧热力条**，按 agent 分色，旁边的小圆点是参与过的 agent。
- **时间范围**：全部、今天、7 天、30 天、上周、自上次额度重置以来、本账期，或自己选起止日期（日历按钮，两端都含）。
- **按模型**：所有 repo 合计的各模型 token 与花费；「不属于任何项目」一栏列出无法归属或被排除的会话，总数始终对得上。
- **隐藏与置顶**。

- 按 token 类型（输入、输出、思考、缓存读写）、按 agent、按模型、按天、按分支，每个会话是怎么归属的，以及这个 repo 占了你各订阅本账期的多少。

</details>

<details>
<summary><strong>订阅价值、额度与联网选项</strong></summary>

- **所有 agent 的订阅价值**：左边是你实际付的月费，右边是本账期的活按 API 计费要多少，以及倍数。默认展示前 3 行，可「展开其余 N 项」，也可拖拽决定哪 3 项排在前面。Claude、Codex、Grok 和 Antigravity 自动识别，其他 agent 可在设置中手动配置；**移除** 会写入墓碑标记彻底隐藏自动识别到的订阅，**重置** 仅清除手动覆盖恢复自动识别，Antigravity 也支持按单个账号清除。
- **悬停看额度**：5 小时与每周窗口用了多少、什么时候重置（Antigravity 额外显示 Claude/GPT 窗口；Command Code 没有额度条）。
- **完全独立取数**：直接读本机日志，并用本地凭据获取额度（Antigravity 走本地 127.0.0.1 语言服务、ChatGPT、Claude、Grok）。只读，凭据只留在内存，绝不上传；设 `KANJO_NO_NETWORK=1`（或配置里 `no_network = true`）可禁用全部联网；离线时回退到 Kanjo 自己的本地额度缓存。Antigravity 同时自动识别 `~/.gemini/antigravity-cli` 与 `~/.gemini/antigravity`。
- **每周查一次价格**：大约每周下载一次 OpenRouter 的公开模型列表（`openrouter.ai/api/v1/models`），以它的价格为准，覆盖 App 自带的价格，新模型和调价不用等 App 更新。想自己定价，写在 `~/.config/kanjo/pricing_overrides.json` 里，你写的永远优先。只是普通下载：不用 key、不用账号，也不发送任何用量信息。下载失败就继续用上一份价格。`KANJO_NO_NETWORK=1` 会连它一起关掉；只想关这一项，在配置里写 `price_refresh = false`。

**Agent 视图**

- 面板顶部切换「项目 / Agent」：每个 agent 一行，显示 token、花费、价值倍数，以及每个额度窗口的刻度条和重置倒计时。
- 悬停或点击某个 agent，可看 token 构成、输出速度、首 token 延迟、模型分布和钱花在哪；Antigravity 还会显示每个 Google 账号的占比。

</details>

<details>
<summary><strong>分享用量卡片</strong></summary>

- 面板底部的图片按钮一键复制分享卡片：总花费、项目马赛克、各 agent 的 token、花费和价值倍数，以及输入 / 输出 / 缓存合计。可以直接粘贴到聊天或帖子里。Mac 和 Windows 生成的是同一张卡片。
- **年度账单**（旁边的图表按钮）：今年用掉的 token（输入、输出、缓存分开）、按 API 价的估算、用得最多的项目、每个月一根柱子、用得最多的一天、最常用的 agent 和缓存命中。可以选年份或任意起止日期，三种样式：深色、浅色、小票。没勾的项目哪里都不算；项目名可以打码成项目 A、B、C。可复制图片或存为 PNG。Mac 和 Windows 都有。

<p align="center">
  <img src="docs/screenshots/share-zh.png" width="640" alt="分享图（中文界面）">
  <img src="docs/screenshots/recap-zh.png" width="360" alt="年度账单（小票样式，示例数据）">
</p>

</details>

<details>
<summary><strong>磁盘清理与日常设置</strong></summary>

- 每个工具的日志、临时 worktree、缓存各占多少空间，哪些能安全回收，清理走废纸篓。
- 能找到 Claude Code 临时目录和 `.claude/worktrees` 里的 git worktree，告诉你哪些已经合并（包括 squash 合并），并可自动清理已合并且无改动的 worktree。
- 统计数据存在永久账本里，删日志不丢历史。

**日常使用**

- **打开即用**：agent 写入新用量时在后台刷新，间隔可选（30 秒、1 分钟、5 分钟、10 分钟）；电脑忙或低电量模式时会推迟。打开面板从不等待刷新。
- **菜单栏金额或 Token 模式**，带紧凑进位与可选的时间范围后缀。
- **默认深色**；设置 → 通用 → 外观可切换浅色或跟随系统。
- **多语言界面**：English、简体中文与 Français，以及本地化的 Token 单位（万/亿、k/M/B、k/M/Md）。
- **应用内更新**（macOS 用 Sparkle，Windows 版自动更新），或 `brew upgrade --cask kanjo`。
- **终端里**：`kanjo usage` 是同样数据的 htop 风格视图，适合通过 SSH 看 Linux 服务器。

</details>

### 归属规则

会话按**它碰过的文件**归属，而不是在哪里启动。每个文件操作给文件所在的仓库记一分；一个仓库拿到 80% 以上就整个会话归它，否则按比例拆分。什么都没碰的按工作目录兜底，兜不住的进一个永远显示的「未归属」桶。项目身份是 git remote，所以 worktree、fork、无 remote 的子仓库和多个 clone 都算一个项目。完整规则见 [ATTRIBUTION.md](ATTRIBUTION.md)。

### 支持的工具

<details>
<summary><strong>各工具的日志路径与归属方式</strong></summary>

| 工具 | 读取的日志 | 归属依据 |
|---|---|---|
| Claude Code | `~/.claude/projects/**/*.jsonl` | 碰过的文件、当前工作目录、scratchpad 路径 |
| Codex CLI | `~/.codex/sessions/**/*.jsonl`（含 `*.jsonl.zst`）、`~/.codex/archived_sessions/**` | 碰过的文件、当前工作目录 |
| Antigravity (CLI / App) | `~/.gemini/antigravity-cli/conversations/*.db`、`~/.gemini/antigravity/conversations/*.db` | 碰过的文件、工作区 |
| Grok CLI | `~/.grok/sessions/**` | 碰过的文件、当前工作目录 |
| Qwen Code | `~/.qwen/chats/*.jsonl`、`~/.qwen/usage/token-usage-*.jsonl` | 碰过的文件、当前工作目录 |
| Command Code | `~/.commandcode/projects/**/*.jsonl` | 碰过的文件、当前工作目录 |
| MiniMax | `~/.minimax/sqlite.db` | 碰过的文件、工作区 |
| OpenCode | `~/.local/share/opencode/opencode.db` | 碰过的文件、目录／worktree |
| Copilot CLI | `~/.copilot/session-state/**`、`~/.copilot/session-store.db` | 碰过的文件、当前工作目录 |
| Pi | `~/.pi/agent/sessions/**/*.jsonl` | 碰过的文件、当前工作目录 |
| WorkBuddy | `~/.workbuddy/projects/**/*.jsonl` | 碰过的文件、当前工作目录 |
| WorkBuddy Intl. | `~/.workbuddy-ai/projects/**/*.jsonl` | 碰过的文件、当前工作目录 |
| Grok Bot | `~/Library/Application Support/Grok Bot/sand-client-persistence/*.blob` | 碰过的文件、当前工作目录 |
| QoderWork | `~/Library/Application Support/QoderWork/data/agents.db` | 碰过的文件、当前工作目录 |
| Qoder CLI | `~/.qoder/projects/**` | 碰过的文件、当前工作目录 |
| Qoder CN | `~/.qoder-cn/projects/**` | 碰过的文件、当前工作目录 |
| ZCode | `~/.zcode/cli/db/db.sqlite` | 目录 |
| Kimi Code | `~/.kimi-code/sessions/**/wire.jsonl` | 碰过的文件、当前工作目录 |
| Muse Code | `~/.local/share/muse/sessions/**/session.jsonl` | 碰过的文件、当前工作目录 |
| CodeBuddy | `~/.codebuddy/projects/**/*.jsonl` | 碰过的文件、当前工作目录 |
| Qoder IDE | `~/Library/Application Support/Qoder/SharedClientCache/cache/db/local.db` | 当前工作目录 |
| Hermes | `~/.hermes/state.db` | 碰过的文件、当前工作目录 |
| OpenClaw | `~/.openclaw` | 碰过的文件、当前工作目录 |
| Devin | `~/.local/share/devin/cli/sessions.db` | 碰过的文件、当前工作目录 |
| MiMo Code | `~/Library/Application Support/mimocode/data/*.db` | 碰过的文件、当前工作目录 |
| Prime Agent | `~/.prime/agent/sessions/**/*.jsonl` | 碰过的文件、当前工作目录 |
| OMP | `~/.omp/agent/sessions/**/*.jsonl` | 碰过的文件、当前工作目录 |
| DeepSeek Harness | `~/.dsh/sessions/**/*.jsonl.zstd`（旧版解压缓存 `~/.tokei/cache/dsh-sessions` 仍作回退） | 碰过的文件、当前工作目录 |
| QwenWork | `~/.qwenworkcn/logs/sessions/**/segments/*.jsonl` | 碰过的文件、当前工作目录 |
| Trae | `~/Library/Application Support/Trae/logs/*/window*/renderer.log` | 会话绑定的仓库 |
| Trae CN | `~/Library/Application Support/Trae CN/logs/*/window*/renderer.log` | 会话绑定的仓库 |

Windows 上 `~` 即 `%USERPROFILE%`，`~/Library/Application Support` 即 `%APPDATA%`。Devin、Muse Code 与 MiMo Code 从 `%LOCALAPPDATA%` 读取，MiMo Code 也会读 `~/.local/share`。

Antigravity 会话自动识别 `~/.gemini/antigravity-cli` 与 `~/.gemini/antigravity`（Antigravity 2.0 app）。MiniMax 与 OpenCode 的共享会话仅计一次。全部本地运行，不上传任何东西，只读 token 数、路径和时间戳，不存对话内容。

**Credits。** Qoder 与 WorkBuddy 会在 token 数旁边给出每条消息的 credits 扣费；Trae 的会话库是加密的，读不到 token 数，Kanjo 只能按它写进日志的 credits 余额来计。三者在会话、项目和总计上都带 `credits` 字段；看不到 token 的地方，API 等值花费保持为 0。

</details>

### 更多指南

<details>
<summary><strong>家庭用量与自托管</strong></summary>

### 家庭用量（可选）

家庭用量上报是**可选功能，默认完全关闭**，需要你自己（或家人）部署家庭服务器。它让共享 AI 套餐（例如 Google AI Ultra）的成员把汇总用量和额度窗口报到私有面板，方便管理员掌握额度池消耗情况。

#### 加入家庭

如果家人已经搭好了服务器，向管理员要**服务器地址**（例如 `https://usage.example.com`）和你的**个人专属令牌**。每人一个，管理员可以随时作废。

| 你的电脑 | 怎么做 |
|---|---|
| Apple 芯片的 Mac（M1 及以后） | 从 [Releases](https://github.com/mammut001/kanjo/releases/latest) 下载 `Kanjo-<版本>-macos.dmg`，按上面的方式安装。 |
| Intel 芯片的 Mac | 下载同一个 DMG，是通用版。 |
| Windows（无需管理员权限） | 在 PowerShell 中运行：<br>`powershell -ExecutionPolicy Bypass -NoProfile -Command '$f=Join-Path $env:TEMP kanjo-family.ps1; irm https://github.com/mammut001/kanjo/releases/latest/download/install-family-windows.ps1 -OutFile $f; & $f -Server https://<你的家庭服务器地址>'`<br>*(在公司电脑上运行前请确认符合公司 IT 规定；如需卸载，运行脚本并加上 `-Uninstall`)* |
| Linux（只上报，无需 root） | 用平时跑 Antigravity 的那个用户，在终端运行：<br>`bash <(curl -fsSL https://raw.githubusercontent.com/mammut001/kanjo/main/scripts/install-family-linux.sh) --server https://<你的家庭服务器地址>`<br>*(会提示粘贴令牌（输入不显示），用 cron 或 systemd 用户定时器每 30 分钟上报一次，并马上发一次。需要 Python 3.9+。卸载：再运行一次并加上 `--uninstall`)* |

1. Mac 端：打开 Kanjo → 设置 → **家庭用量**，打开开关，选择 **加入家庭**，填入服务器地址并粘贴令牌（安全存储在 macOS 钥匙串中）。
2. 完成。Kanjo 在每次刷新数据后自动上报，最多每 15 分钟一次；点 **立即上报** 可以马上发一次。

会上报什么：按天、周、月汇总的 token 数和 API 等价金额、模型名称，以及 Antigravity 的额度百分比和重置时间。默认只统计 Antigravity。不会上报：项目名、文件路径、git 地址、对话标题和内容、账号邮箱。

#### 自己部署家庭服务器

如果你是共享套餐的管理员并希望自己部署服务器：

1. 按照 **[family-server 部署教程](family-server/DEPLOY.md)** 操作。需要一台装有 Docker 的 Linux VPS、一个托管在 Cloudflare 上的域名以及一个启用 Google 登录的 Firebase 项目。
2. 管理员用 Google 账号登录面板（只放行白名单里的邮箱），在面板的 **设置** 里填计费周期开始日，并在服务器上生成或作废成员令牌：
   ```bash
   docker exec family-app python -m family_server member add "<名字>"     # 令牌只打印这一次
   docker exec family-app python -m family_server member revoke "<名字>"
   ```
3. 管理员自己的 Mac 如果也想上报用量，直接在 Kanjo 设置中切到「加入家庭」填入自己的令牌即可。

</details>

<details>
<summary><strong>构建、公证与发布 Mac 版</strong></summary>

### 构建公证发布包

发布包支持通过 Apple 公证服务进行公证。

1. 在 macOS 钥匙串中保存一次凭据（在 [appleid.apple.com](https://appleid.apple.com) 生成 App 专用密码）：
   ```bash
   xcrun notarytool store-credentials kanjo-notary --apple-id <你的-apple-id> --team-id Z5D5N7CU6L
   ```
2. 打包、签名并公证：
   ```bash
   cd ui && KANJO_NOTARY_PROFILE=kanjo-notary ./package.sh
   # 或使用 --notarize 参数（默认使用 'kanjo-notary' profile）：
   cd ui && ./package.sh --notarize
   ```
该流程会将应用提交至 Apple 公证服务，装订（staple）公证票据至 `Kanjo.app`，重新构建 zip 与 DMG，对 DMG 签名并完成公证与装订。

### 发布 macOS 更新

Mac 用户在应用里点一下就能更新：Kanjo 内置 [Sparkle 2](https://sparkle-project.org)，从 GitHub Releases 读取 appcast。

发布机上做一次：

```bash
# 生成 EdDSA 签名密钥；私钥留在登录钥匙串的 "kanjo" 账号下
ui/.build/artifacts/sparkle/Sparkle/bin/generate_keys --account kanjo
# 把打印出来的公钥填进 ui/Resources/sparkle-public-ed-key.txt
```

这个文件还是占位符时，本地构建照常但不会写 `SU` 键（更新关闭），`./package.sh --notarize` 也会直接拒绝。

每次发布：

```bash
cd ui && ./package.sh --notarize          # 产出 build/Kanjo-<版本>-macos.zip（已公证、已装订）
cd .. && ./scripts/make-appcast.sh 0.6.0  # 产出 build/appcast.xml，用 sign_update --account kanjo 签名
gh release create v0.6.0 \
  ui/build/Kanjo-0.6.0-macos.zip ui/build/appcast.xml ui/build/Kanjo-0.6.0-macos.dmg \
  --title "Kanjo 0.6.0" --notes "..."
```

`appcast.xml` 必须和 zip 一起作为 release 资源上传：`SUFeedURL` 指向
`https://github.com/mammut001/kanjo/releases/latest/download/appcast.xml`，已安装的副本读到的就是最新一次发布。
`CFBundleVersion` 由版本号派生（`major * 10000 + minor * 100 + patch`，例如 `0.6.0` → `600`），每次发布必须变大。
发现更新时，菜单栏面板顶部会出现一行「Kanjo X 可供更新 — 更新」；点它会打开 Sparkle 的窗口，
点「安装」即就地安装并重新启动。

</details>

### 和 Tokei 的关系

[Tokei](https://github.com/cclank/tokei)（時計）看额度和每日用量，Kanjo（勘定）看一个 repo 的总账。两者读同样的日志、共用一份价格表，仅此而已；Kanjo 自己抓取额度，不需要安装 Tokei。

workbuddy、workbuddy_ai、grok_bot、qoderwork、qodercli、qodercli_cn、zcode、kimicode、musecode、codebuddy、qoder_ide、hermes、openclaw、devin、mimocode、prime_agent、omp、deepseek_harness 与 qwenwork 的日志解析器改写自 Tokei（MIT 协议，github.com/cclank/tokei）。

MIT 协议。
