# CLI ↔ UI 数据契约 (Data Contract)

CLI 和 UI 分别独立开发，唯一的接口是这份 JSON。
CLI 负责产出它，UI 负责消费它。双方都不能改这份格式而不改本文档。

正式名：**Kanjo（勘定）**。命令和包名 `kanjo`，菜单栏应用 `Kanjo`。

---

## 1. 产出方式

```bash
kanjo export            # 输出 JSON 到 stdout
kanjo export -o data.json
```

UI 是 macOS 菜单栏 SwiftUI 应用。它有两种取数方式：
执行 `kanjo export` 读 stdout，或直接读一个已导出的 JSON 文件。
两种方式的内容完全相同，都是本文档定义的格式。

---

## 2. 顶层结构

```jsonc
{
  "schema_version": 1,
  "generated_at": "2026-10-23T10:00:00Z",     // ISO 8601 UTC
  "generated_by": "kanjo 0.1.0",             // 产出工具和版本
  "timezone": "Asia/Shanghai",                // IANA 时区名；所有 YYYY-MM-DD 日期按此时区划分
  "currency": "USD",                          // 第一版固定 USD，UI 不需要处理其他币种
  "cost_note": "API-equivalent cost estimated from public API prices. Not actual subscription spend.",
  "config": {
    "dominant_threshold": 0.8,
    "wsl": {"enabled": false}                 // 仅 Windows 且装了 WSL 发行版时出现：是否也读 WSL 里的日志（`wsl.enabled`）
  },
  "quota_windows": {                          // 各 agent 的额度窗口，供 UI 的「Since reset」范围用；拿不到的 agent 不出现
    "claude": {
      "weekly_resets_at": "2026-10-27T10:00:00Z",   // 下次周重置，ISO 8601 UTC
      "weekly_window_hours": 168,
      "weekly_used_percent": 57.0,                   // 本周窗口已用百分比 0–100；缓存没有、manual 来源或缓存里的窗口已过时为 null
      "five_hour_resets_at": "2026-10-24T09:30:00Z", // 可为 null
      "five_hour_window_hours": 5,                   // agent 没有 5 小时窗口时为 null；窗口已结束（five_hour_resets_at 为 null）时仍保留，UI 据此显示「窗口已结束」
      "five_hour_used_percent": 13.0,                // 5 小时窗口已用百分比；five_hour_resets_at 为 null 时为 null
      "source": "cache"                              // 数据来源：live（本次运行直连获取：Claude, Codex, Grok, Antigravity, Copilot；Claude 支持 Keychain OAuth API、Claude Desktop HTTP 缓存回退与 ~/.claude.json 回退）| cache（读 Kanjo 自己的 ~/.local/share/kanjo/quota_cache.json）| manual（配置 weekly_reset / weekly_resets_at）| desktop（见下）
    },
    // 仅 Windows、仅 claude：Claude 桌面版的 plan-usage-history.json 只记百分比，不记重置时间。
    // 没有其他来源时 claude 条目是 {"source": "desktop", "weekly_resets_at": null, "five_hour_resets_at": null,
    // "observed_at": "<读到百分比的时刻>", "weekly_used_percent": …, "five_hour_used_percent": …}；这是
    // weekly_resets_at 唯一允许为 null 的情况，且不进手机导出和家庭上报。样本超过 7 天不用，5 小时百分比超过
    // 5 小时不用。有 manual / cache 条目时只把当前窗口内的百分比补进去（同时带 observed_at），source 不变。
    "codex": { "weekly_resets_at": "...", "weekly_window_hours": 168, "weekly_used_percent": 24.0, "five_hour_resets_at": "...", "five_hour_window_hours": 5, "five_hour_used_percent": 8.0, "source": "cache" },
    "grok":  { "weekly_resets_at": "...", "weekly_window_hours": 168, "weekly_used_percent": 42.0, "five_hour_resets_at": null, "five_hour_window_hours": null, "five_hour_used_percent": null, "source": "cache" },
    "copilot": {
      "weekly_resets_at": "...", "weekly_window_hours": 720, "weekly_used_percent": 100.0,
      "weekly_used": 20000.0, "weekly_limit": 20000.0, "weekly_unit": "credits", // 可选计数型额度字段（如 Copilot AI Credits / Premium Requests）
      "five_hour_resets_at": null, "five_hour_window_hours": null, "five_hour_used_percent": null, "source": "cache"
    },
    "antigravity": {
      "weekly_resets_at": "...", "weekly_window_hours": 168, "weekly_used_percent": 80.1,
      "five_hour_resets_at": "...", "five_hour_window_hours": 5, "five_hour_used_percent": 25.0, "source": "cache",
      "extra_windows": [                             // 可选附加窗口列表（如 Antigravity 的 Claude/GPT 组，或 Claude 的分模型 7d 窗口；Gemini 组填入标准 5h/weekly 字段）
        {
          "id": "antigravity-3p-weekly",
          "title": "Claude/GPT Weekly",
          "used_percent": 10.0,
          "resets_at": "...",
          "window_hours": 168
        }
      ]
    }
  },
  "provider_balances": [                      // 可选：本地读取凭据后抓取的按量 API 账号余额（如 DeepSeek、OpenRouter、Moonshot）；拿不到时省略；--public-summary / --family-report 不含
    {
      "provider": "deepseek",
      "label": "DeepSeek",
      "balance": 36.63,
      "currency": "CNY",
      "granted": 0.0,                         // 可选：赠送额度
      "topped_up": 36.63,                     // 可选：充值余额
      "fetched_at": "2026-12-15T01:00:00Z",
      "source": "live"                        // "live" | "cache"
    }
  ],
  "subscriptions": {                          // 各 agent 的订阅档位，供 UI 的「Subscription value」卡和「This billing cycle」范围用；拿不到的 agent 不出现。配置里 `subscriptions.<agent>.plan = "none"` 是显式墓碑：该 agent 即使有检测源或 attribution.toml 的档位也不出现（unset 只清 overrides.json，挡不住这两者）；Antigravity 的逐账号套餐比墓碑更晚，仍能把它带回来
    "claude": {
      "plan": "max_5x",                       // 内部 key：claude 用 pro | max_5x | max_20x；codex 用 free | go | plus | pro | team | business；antigravity 用 google_ai_pro | google_ai_ultra；grok 用 supergrok | supergrok_lite | supergrok_heavy | premium | premium_plus；copilot 用 free | pro | pro_plus | business | enterprise；minimax 用 starter | plus | max；qwen 用 coding_plan | pro；commandcode 用 go | goat | provider | pro | max；opencode 用 go；未知档位原样给出
      "plan_label": "Claude Max 5x",          // 显示名
      "monthly_price_usd": 100.0,             // 档位未知时为 null
      "cycle_start": "2026-10-25T00:00:00Z",  // 当前账期起点，ISO 8601 UTC（按 anchor_day 在报告 timezone 的 00:00 折算）
      "cycle_end": "2026-11-25T00:00:00Z",    // 下一账期起点
      "anchor_day": 25,                       // 每月几号开新账期；rolling_30d 时为 null
      "cycle_source": "subscription_date",    // subscription_date（从订阅创建日推出）| manual（用户设置）| rolling_30d（不知道续费日：cycle_start = 现在往前 30 天，cycle_end = 现在，anchor_day 为 null；UI 标「day assumed」并引导设置）
      "extra_usage_enabled": false,           // Claude 的 hasExtraUsageEnabled：true 表示超额会真实扣款，UI 要单独标出
      "source": "detected",                   // detected（本机读到）| manual（用户配置）
      "accounts_priced": 2,                   // 可选（仅 antigravity 且至少为一个账号配置了计划时出现）：已配置计划的账号数；此时 monthly_price_usd 为各已配账号月费之和（有账号月费未知时为 null），plan_label 为汇总标签（如 "Google AI Ultra ×2 + Google AI Pro"）
      "account": {                            // 可选：检测到的账号信息；拿不到时不出现；--mobile 导出不含该字段
        "email": "user@example.com",          // 账号邮箱
        "name": "Jane Doe"                    // 显示名或组织名；无对应信息时为 null
      }
    }
  },
  "antigravity_accounts": {                   // 可选：Antigravity 账号使用量与登录状态；无历史账号、无保存登录且无有效逐账号套餐配置时不出现；--mobile / --family-report / --public-summary 导出不含该字段
    "window_start": "2026-11-06T10:00:00Z",   // 本额度周起点（优先取 live quota window 下 weekly_resets_at - weekly_window_hours；无有效额度周则取 subscriptions 账期起点；否则为 now - 7 天）
    "window_kind": "quota_week",              // "quota_week" | "billing_cycle" | "last_7_days"
    "current": "alex@example.com",            // 最新 launch span 检测到的当前 agy 账号，或 null
    "accounts": [                             // 所有历史记录中见过的账号（全周期）、已保存登录的账号，以及配置了有效逐账号套餐（antigravity_accounts.<email>.plan，非 "none"）的账号；用量指标覆盖 [window_start, now]
      {
        "email": "alex@example.com",
        "tokens": 482000,
        "cost_usd": 3.856,
        "messages": 142,
        "last_seen": "2026-11-13T11:45:00Z",  // 全周期最后活跃时间，ISO UTC 或 null
        "saved_login": true,                  // 是否有已保存登录副本供一键切换（macOS 在 Keychain；Windows 在凭据管理器，未开启第 14 节的开关时恒为 false）
        "plan": {                             // 可选：用户在配置中为该账号设置的订阅档位（antigravity_accounts.<email>.plan）；未配置或为 "none" 时不出现
          "plan": "google_ai_ultra",
          "plan_label": "Google AI Ultra",
          "monthly_price_usd": 249.99
        },
        "quota": {                            // 可选：该账号最后一次采集到的 live 额度快照：读数自带账号时记给那个账号，否则记给 CLI 当前账号（随切换保留各自最后一次读数）；从未采到时不出现
          "captured_at": "2026-11-17T21:30:00Z",
          "windows": [                        // 与实时额度卡一致的窗口列表（主周/5h 窗口及 extra_windows）；resets_at 已过时 used_percent 为 null
            { "id": "weekly", "title": "Weekly", "used_percent": 10.0, "resets_at": "2026-11-24T15:07:30Z", "window_hours": 168 },
            { "id": "five_hour", "title": "5-hour", "used_percent": 26.0, "resets_at": "2026-11-17T23:00:00Z", "window_hours": 5 }
          ]
        }
      }
    ],
    "by_day": [                               // 导出覆盖的全历史中，按报告时区本地日与账号归属聚合的每日 Antigravity 用量；按 day 升序、同日按 email 升序（null 排最后）
      {
        "day": "2026-11-17",
        "email": "alex@example.com",          // 未归属到任何账号的消息为 null
        "tokens": 482000,
        "cost_usd": 3.856,
        "messages": 142
      }
    ],
    "unknown": {                              // 本窗口未归属到账号的 Antigravity 消息用量
      "tokens": 12000,
      "cost_usd": 0.096
    }
  },
  // 账号归属：agy 会话按 agy 启动日志归属；桌面客户端会话只按 Kanjo 自己的登录记录
  // （数据目录下的 antigravity-app-logins.jsonl，每次扫描读一次客户端 app_storage.json 的
  // agy.onboarding.lastLoginUsername）归属：消息前后最近两条记录账号相同则归该账号，
  // 晚于最后一条记录 2 小时内归最后一条的账号，其余（含开始记录之前）为未知。
  "totals": { /* Aggregate */ },
  "projects": [ /* Project */ ],              // 按 cost 降序
  "perf_by_day": [ /* PerfByDay */ ],         // 可选：按 day × agent × model 累加的输出速度与 TTFT 直方图；无样本时不出现；--family-report / --public-summary 不含
  "buckets": {
    "unattributed": { /* Aggregate */ },
    "excluded":     { /* Aggregate */ },
    "parse_failed": { "sessions": 0, "files": [] }
  }
}
```

**不变量**：`totals.cost == sum(projects[].cost) + buckets.unattributed.cost + buckets.excluded.cost`
（浮点误差容忍 0.01）。tokens、sessions 与 credits（`totals.credits`）同理。UI 可以用它做对账显示。

- `parse_failed` 没有金额，不参与不变量。不变量覆盖的是**所有成功解析的日志**。
- `sessions` 的口径是「各项之和」：按比例拆分的会话在每个项目各算 1，所以 `totals.sessions` 可能大于真实会话数。
  `totals` 另有 `unique_sessions` 字段给出去重后的真实会话数（见下）。

---

## 3. 共用类型

### Tokens

```jsonc
{
  "input": 0,          // 非缓存输入
  "output": 0,         // 含 thinking
  "cache_read": 0,
  "cache_write": 0,
  "thinking": 0,       // output 的子集，仅供展示；有的 agent 为 0
  "total": 0           // input + output + cache_read + cache_write
}
```

### Aggregate

```jsonc
{
  "cost": 12.34,          // USD，保留 4 位小数
  "credits": 0.0,         // 按 credits 计费的 agent（Qoder、WorkBuddy、Trae）消耗的 credits，保留 4 位小数；其余 agent 为 0
  "tokens": Tokens,
  "sessions": 10,         // 去重后的会话数；按比例拆分的会话在每个项目各算 1
  "first_active": "2026-08-01",   // YYYY-MM-DD，按顶层 timezone 划分，可为 null
  "last_active":  "2026-10-22"
}
```

`totals` 在 Aggregate 之上多一个字段：

```jsonc
{ "unique_sessions": 118 }   // 去重后的真实会话数（含未归属和已排除，不含 parse_failed）
```

### Agent 标识

`agent` 字段用固定小写 key，`label` 用显示名：

| agent | label |
|---|---|
| `claude` | Claude Code |
| `antigravity` | Antigravity |
| `codex` | Codex CLI |
| `grok` | Grok CLI |
| `qwen` | Qwen Code |
| `commandcode` | Command Code |
| `minimax` | MiniMax |
| `opencode` | OpenCode |
| `copilot` | Copilot CLI |
| `pi` | Pi |
| `workbuddy` | WorkBuddy |
| `workbuddy_ai` | WorkBuddy Intl. |
| `grok_bot` | Grok Bot |
| `qoderwork` | QoderWork |
| `qodercli` | Qoder CLI |
| `qodercli_cn` | Qoder CN |
| `zcode` | ZCode |
| `kimicode` | Kimi Code |
| `musecode` | Muse Code |
| `codebuddy` | CodeBuddy |
| `qoder_ide` | Qoder IDE |
| `hermes` | Hermes |
| `openclaw` | OpenClaw |
| `devin` | Devin |
| `mimocode` | MiMo Code |
| `prime_agent` | Prime Agent |
| `omp` | OMP |
| `deepseek_harness` | DeepSeek Harness |
| `trae` | Trae |
| `trae_cn` | Trae CN |
| `qwenwork` | QwenWork |

后续接入的 agent 在此表追加。UI 对未知 key 要能正常显示（用 label 兜底）。

上表是 agent 级的 label（`by_agent`、合计、额度、套餐都用它）。同一个 agent 有多个来源时，**会话**（Session）的 `label` 用来源名，`agent` 不变：

| agent | 来源 | 会话 label |
|---|---|---|
| `antigravity` | 桌面客户端（`~/.gemini/antigravity/conversations`、`~/.gemini/antigravity-ide/conversations`） | Antigravity App |
| `antigravity` | CLI（`~/.gemini/antigravity-cli/conversations` 及其他目录） | agy |

- 子代理对话跟随主对话的来源。
- 来源随会话存进账本；没记来源的老账本行按它记录的数据库路径判断，路径也判断不了的标 `agy`。
- UI 汇总到 agent 一级时（含只出现在桶里的会话）用 agent 级 label，不用会话的来源名。

---

## 4. Project

```jsonc
{
  "id": "github.com/cclank/tokei",     // 规范化 remote，或无 remote 时的绝对路径（无 remote 的仓库根目录，或不在 git 仓库里的工作目录本身）
  "name": "tokei",                      // 显示名：remote 最后一段或目录名
  "remote": "github.com/cclank/tokei",  // 无 remote 时为 null
  "paths": [                            // 映射到此项目的所有本地路径，含 worktree
    "/Users/dogecoin/Documents/GitHub/tokei"
  ],
  "path_missing": false,                // 所有 paths 都不存在时为 true

  // Aggregate 字段直接平铺
  "cost": 80.1,
  "credits": 0.0,
  "tokens": Tokens,
  "sessions": 40,
  "first_active": "2026-08-01",
  "last_active": "2026-10-22",

  "by_agent": [
    { "agent": "claude", "label": "Claude Code", "cost": 60.0, "credits": 0.0, "tokens": Tokens, "sessions": 30 }
  ],
  "by_model": [
    { "model": "claude-opus-5-5", "agent": "claude", "cost": 50.0, "credits": 0.0, "tokens": Tokens, "estimated": false }
  ],
  "by_day": [
    { "day": "2026-10-22", "cost": 3.2, "credits": 0.0, "tokens": 120000,     // 按 day 升序；tokens 是 total
      "by_agent": { "claude": 2.1, "codex": 1.1 },             // 当天各 agent 的 cost，和等于 cost；没用过的 agent 不出现
      "by_agent_tokens": { "claude": 80000, "codex": 40000 } } // 当天各 agent 的 tokens.total，和等于 tokens
  ],
  "by_branch": [
    { "branch": "main", "cost": 40.0, "sessions": 12 }
  ],
  "sessions_detail": [ /* Session */ ]                       // 按 started 降序
}
```

- `by_agent`、`by_model` 按 cost 降序。
- `by_model.estimated = true` 表示该模型价格是按家族回退估的。
- 新版导出和手机快照中的项目和未归属／排除桶可带 `by_model_by_day`。每项以 `day`、`model`、`agent` 标识，含 `cost`、`tokens`、`estimated`，有 credits 时还有 `credits`，用于日期筛选时直接汇总日内模型用量。旧报告可能缺少此数组。
- `by_day` 覆盖项目活跃的每一天，没活动的天不出现。每天的 `by_agent` 是 {agent key: cost}，
  各项之和等于当天 `cost`（容忍 0.01）。UI 遇到缺这个字段的旧数据要能回退到项目级的主力 agent。
- `by_branch`：项目下**没有任何会话带分支**时给空数组；否则分支未知的会话归 `"(unknown)"`。按 cost 降序。
- `path_missing = true` 的项目：目录已不存在，读不到 remote，所以 `id` 是路径、`remote` 为 null，
  除非用户在配置的 aliases 里把该路径映射到了某个 remote。

---

## 5. Session

```jsonc
{
  "id": "4993772f-f370-4207-898b-fdca6ed5fe59",
  "agent": "claude",
  "label": "Claude Code",
  "started": "2026-10-12T09:30:00Z",   // 第一条消息的时间戳
  "ended":   "2026-10-12T11:02:00Z",   // 最后一条消息的时间戳；只有一条时等于 started。必填
  "cwd": "/Users/dogecoin/Documents/GitHub/FocusApp",   // 日志里没有工作目录时为 null
  "branch": "release-1.4.5",          // 可为 null
  "models": ["claude-opus-5-5", "claude-haiku-5-5"],
  "cost": 4.21,                        // 此会话归到本项目的那部分
  "credits": 0.0,                      // 此会话归到本项目的 credits；按 credits 计费的 agent 才有非 0 值
  "tokens": Tokens,                    // 同上，已按 share 拆分
  "share": 1.0,                        // 归到本项目的比例，0 < share <= 1
  "attribution": "dominant",           // 见下表
  "subagents": 3,                      // 跟随本会话归属的子代理数
  "title": "fix quota reset"           // 会话首条用户消息的前 80 字，可为 null
}
```

`attribution` 取值：

| 值 | 含义 |
|---|---|
| `dominant` | 文件操作信号 ≥ 阈值，整个会话归此项目 |
| `split` | 多项目按比例拆分，`share < 1` |
| `cwd` | 零文件信号，按 cwd 归属（含不在 git 仓库里的文件夹自成的项目，见 ATTRIBUTION.md 4.3） |
| `scratchpad` | 零文件信号，按 scratchpad 路径归属 |
| `override` | 用户配置强制归属 |

---

## 5.1 性能统计 (`perf_by_day`)

可选顶层数组，按本地自然日 × `agent` × `model` 累加模型输出速度与首字延迟（TTFT）；没有任何有效样本时省略或为空。按 `(day, agent, model)` 升序排列。

```jsonc
"perf_by_day": [                       // 按 day、agent、model 升序；无样本时不出现或为空
  { "day": "2026-11-17",               // 请求结束时刻所在本地自然日（按顶层 timezone）
    "agent": "claude",
    "model": "claude-opus-5-5",        // 与 by_model 行相同的模型标识
    "o": 51234,                        // 有效样本的输出 token 之和
    "g": 412.337,                      // 生成耗时之和（秒，保留 3 位小数）
    "n": 180,                          // 有效样本请求数
    "th": { "47": 3, "52": 10 } }      // TTFT 直方图：分桶下标（字符串） -> 计数；无 TTFT 时可为 {}
]
```

规则：
- 每次模型请求记为一个样本：输出 token、生成秒数、以及拿得到时的 TTFT 秒数。去重后的每条消息只计入一次，不按项目拆分重复计算。
- 过滤条件：丢弃 `output < 20`、`gen <= 0.2` 或 `gen > 1800` 秒、以及 `output / gen > 3000` 的异常样本（Antigravity 的流式时长仅覆盖回复文本，样本输出 token 取 `max(output - thinking, 0)`）。
- TTFT 仅在 `0 <= ttft <= 120` 秒时记入直方图 `th`。第 0 桶为 `[0, 0.05)` 秒；第 `k >= 1` 桶为 `[0.05 * 1.05^(k-1), 0.05 * 1.05^k)` 秒。
- 消费端（UI）任选一天/agent/模型集合时，将所选行的 `o`、`g`、`n` 及 `th` 各桶计数直接相加：
  - 平均输出速度 = `Σo / Σg`（tokens/s）。
  - TTFT 中位数 = 直方图分位数桶内线性插值（偶数样本取中间两个秩的均值）。
- `--family-report` 与 `--public-summary` 输出**不包含** `perf_by_day`；`--mobile` 保留它（iPhone 的 Agents 详情靠它显示输出速度与 TTFT）。

---

## 6. 桶 (Buckets)

`unattributed` 和 `excluded` 是 Aggregate，另加 `sessions_detail`（Session 数组，`share = 1`，`attribution` 分别为 `"none"` 和 `"excluded"`）。

`parse_failed`：

```jsonc
{ "sessions": 2, "files": ["/Users/.../broken.jsonl"] }
```

`files` 列出每个解析失败的日志文件，`sessions == len(files)`。

---

## 6.1 时间范围（UI 侧计算）

UI 提供范围切换：`All`、`7d`（含今天的最近 7 个自然日）、`30d`、`Last week`（上一个周一到周日）、
`Since reset`（各 agent 自己的周窗口起点 = `weekly_resets_at - weekly_window_hours`，缺 `quota_windows` 的 agent 在该范围下不计入并在 UI 标明）、
`Billing cycle`（各 agent 自己的 `subscriptions[agent].cycle_start` 到现在，缺 `subscriptions` 的 agent 不计入并标明）、
`Custom dates`（用户选的起止两天，两端都含，按报告 `timezone` 切天；Mac 和 Windows 版有，iPhone 版没有）。
范围内的项目 cost / tokens 由 `by_day` 的 `by_agent` / `by_agent_tokens` 按天累加得出；sessions 数按会话在该范围内有用量计入（优先使用会话的按日数据，否则以 [started, ended] 与范围区间有重叠即计入）。非 All 范围下的 By model 及桶的花费与 tokens 仅计入范围内的份额（优先使用会话按日数据，否则按范围用量比例与区间重叠缩放，使得模型行总 token 数与总览 hero 保持严格一致）。
对账行只在 `All` 下显示。`cost_note` 在任何范围下都显示。

## 7. UI 必须展示的内容

1. 顶部横幅：`cost_note` 原文，不可隐藏。
2. 项目列表，按 cost 降序，每行：name、cost、sessions、last_active，以及能看出用了哪些 agent 的标记（色点、色块或小条形均可）。
3. 项目详情：by_agent、by_model、by_day 时间线、by_branch、sessions_detail 表。
4. 三个桶各一行，显示数量和金额，即使为 0。
4.1 **Subscription value 卡**（`subscriptions` 非空时）：每个有订阅的 agent 一行：plan_label、月费、本账期 API 等价用量、倍数（用量 ÷ 月费，月费为 null 时不显示倍数）、`extra_usage_enabled` 为 true 时标「extra usage on」。悬停一行时浮出额度卡（该 agent 有 `quota_windows` 时）：5 小时窗口和周窗口各一行，进度条（≥ 80% 警示色，≥ 95% 红色）、已用百分比、「X 后重置 · 绝对时间」；窗口已结束时显示「—」和「Window ended」。没有额度数据的 agent 不出卡片。卡片固定一句说明：
   「You pay the flat fee on the left. The number on the right is what the same work would cost on API billing.」不可隐藏。
   项目详情页：对每个有订阅的 agent 显示一行「This repo: N% of your <plan_label> usage this cycle」。
5. 对账行：`totals.cost` 与各项之和，差异超过 0.01 时高亮。

---

## 8. 版本

`schema_version` 变更规则：加字段不升版本，改字段含义或删字段升版本。
UI 遇到更高的 `schema_version` 显示警告但继续渲染。

---

## 9. 账本 (Ledger)

CLI 把每个解析过的会话永久存入账本 `~/.local/share/kanjo/ledger.json`（目录可用 `KANJO_DATA_DIR` 覆盖）。
原始日志文件被删除后，它的会话仍从账本读出并计入导出，所以**清理磁盘不会丢统计**。
账本损坏时，读得出的行和 `ledger.meta.json` 里的副本会用来重建；原文件改名为 `ledger.json.unreadable-<时间>` 保留，不会被覆盖。`ledger.journal.jsonl` 里读不出的行会跳过，合并前整个文件同样改名保留。
导出文档顶层多一个可选对象：

```jsonc
"ledger": {
  "path": "/Users/alice/.local/share/kanjo/ledger.json",
  "sessions": 611,            // 账本里的会话数
  "orphaned": 120,            // 其中原始文件已不存在、只靠账本保留的
  "updated_at": "2026-10-25T10:00:00Z"
}
```

## 10. 磁盘报告 (`kanjo disk --json`)

和 `export` 是两份独立的文档。UI 的 Disk 页读这一份。

```jsonc
{
  "schema_version": 1,
  "generated_at": "2026-10-25T10:00:00Z",
  "total_bytes": 59000000000,
  "reclaimable_bytes": 31000000000,     // 所有 deletable != "never" 且 blocked 为空的条目之和
  "agents": [
    {
      "agent": "codex", "label": "Codex CLI",
      "bytes": 11800000000,
      "entries": [
        {
          "id": "codex:sessions",              // 稳定标识，clean 用它指定目标
          "kind": "sessions",                  // sessions | scratch | worktrees | cache | memory | other
          "path": "/Users/alice/.codex/sessions",
          "bytes": 4600000000, "files": 248,
          "oldest": "2026-06-30", "newest": "2026-10-25",   // YYYY-MM-DD
          "deletable": "after_import",         // always | after_import | when_clean | never
          "blocked": [],                       // 非空表示现在不能删，每项是原因：
                                               //   "not_imported"（账本未收录全部文件）
                                               //   "uncommitted_changes"（worktree 有未提交改动）
                                               //   "active"（24 小时内有修改，或被运行中的进程占用）
          "note": "Session logs. Numbers are kept in the ledger after deletion."
        },
        {
          "id": "claude:worktree:-Users-alice-app/0f3c…/scratchpad/wt-fix",  // 相对扫描根目录的完整路径，稳定且唯一
          "kind": "worktrees",
          "path": "/tmp/claude-501/-Users-alice-app/0f3c…/scratchpad/wt-fix",
          "bytes": 812000000, "files": 5120,
          "oldest": "2026-10-01", "newest": "2026-10-20",
          "deletable": "when_clean", "blocked": [],
          "note": "Git worktrees. Removed with git worktree remove when clean and idle.",
          "merged": true,                      // 仅 worktrees 条目有：分支是否已合并进默认分支；null = 无法判断
          "merged_into": "origin/main"         // 比较用的默认分支 ref；无默认分支时为 null
        }
      ]
    }
  ]
}
```

- Worktree 条目来源：Codex 的 `~/.codex/worktrees/*`（`codex:worktree:<相对路径>`）；Claude Code 草稿目录（`/tmp/claude-<uid>`，Windows 为 `%TEMP%\claude`，没有 uid）里最多 6 层深的 linked worktree（`.git` 是指向 `<repo>/.git/worktrees/<name>` 的文件；跳过 `node_modules` / `.build` / `.git` / `DerivedData` 等，不进入已找到的 worktree），id 为 `claude:worktree:<相对草稿根目录的路径>`；已知仓库（来自 `kanjo export` 的仓库缓存）下的 `<repo>/.claude/worktrees/*`，id 为 `claude:repo-worktree:<仓库目录名>/<名字>`。
- Claude 草稿目录按会话拆分：每个 `<project>/<session>` 目录是一条 `claude:scratch:<project>/<session>`（不含其中的 worktree），`claude:scratch` 只剩根目录和项目目录里零散的文件。各条目字节数互不重叠。`kanjo disk clean claude:scratch` 表示“全部 Claude 草稿条目”（每条各自判断 `blocked`）；清理含有其他条目的目录时只移动它们之外的内容，worktree 原地保留。
- `merged`（worktrees 条目，新增字段，旧客户端可忽略）：离线判断，默认分支依次取 `origin/HEAD` 指向的分支（如 `origin/main`）、`origin/main`、`origin/master`、本地 `main`、`master`。HEAD 是默认分支的祖先即为已合并；或 squash 合并：从 merge-base 到 HEAD 改动过的每个文件在默认分支末端内容完全相同（分支上删掉的文件在默认分支上也不存在），且分支至少有一个提交。git 失败或找不到默认分支时为 `null`。结果按（路径，HEAD sha，默认分支 sha）缓存。
- 已合并 worktree 的 `blocked`：有未提交改动（含未被忽略的未跟踪文件）→ `uncommitted_changes`；一小时内有文件写入，或有进程的工作目录或打开的文件在里面（git 自己的 `fsmonitor--daemon` 不算）→ `active`。POSIX 用 `lsof`（尽力而为），`lsof` 不可用或超时时视为未知，同样记 `active`；Windows 把目录改名成它自己（名字和时间戳不变，NTFS 在有进程占用时拒绝），正在运行的程序或已加载的库不会挡住改名，所以里面任何 `.exe` / `.dll` / `.pyd` / `.node` 打不开写入也算占用（只读文件除外）；`disk clean` 在 `git worktree remove` 前再问一次，并给 remove 加 `core.longpaths=true`，避免超过 260 字符的路径让工作树只删掉一半。Windows 上本身是 junction 的 worktree 一律 `refused`（git 只删自己的记录，文件原地保留）。未合并或 `merged` 为 `null` 的 worktree 仍按 24 小时规则。
- `scratch` 条目在 24 小时规则之外：mtime 已空闲时用一次全局 `lsof`（列出各进程的 cwd 与打开文件路径）判断是否占用；探测未知时 `blocked` 含 `active`。`kanjo disk clean` 整次调用对 `scratch` 再跑一次同样的全局探测（不是按条目各探一次）。Windows 没有 `lsof`，对每个条目用上面的目录探测（在扫描线程和 git 进程都结束之后做，免得扫描自己被算成占用）。
- `kind` 与 `deletable` 的默认对应：`cache` → always；`sessions` → after_import；`scratch` / `worktrees` → when_clean；`memory`（如 Antigravity 的跨会话记忆）→ never；`other` → never。
- `kanjo disk clean <id>... [--older-than 30d] [--dry-run] [--yes]`：只对 `blocked` 为空的条目生效；文件移入 `~/.Trash/kanjo-<时间戳>/`，不直接删除；git worktree 通过主仓库 `git worktree remove` 拆除；没有 `--yes` 时等同 `--dry-run`。输出 JSON：`{ "moved": [...路径], "freed_bytes": N, "skipped": [{ "id", "reason" }] }`。
  - Windows 上没有 `~/.Trash`：文件和目录交给回收站（`SHFileOperationW`，`FOF_ALLOWUNDO`），结果里额外带 `"trash_dir": "Recycle Bin"`（字面字符串，不是路径）。`moved` / `freed_bytes` / `skipped` 的含义不变；被别的程序占用而移不动的文件是单条 `{ "id": <条目 id>, "reason": "move_failed" }`，不影响同一条目里的其他文件。显式给了 `trash_dir`（或 `KANJO_TRASH_DIR`）时仍按普通目录移动。
  - 会话目录带 `--older-than` 时以会话为单位：一个会话只要有一个日志比期限新，或还没导入，它的其他文件（项目目录、标题、附件、子代理日志）就一起留下。没导入的日志在 `skipped` 里列出（`not_imported`），因会话仍在使用而留下的文件不列出。
  - 按文件移动（如 `--older-than`）中途失败时：`moved` / `freed_bytes` 仍列出已成功移动的路径与字节；未移动的文件出现在 `skipped` 里（`id` 为文件路径，`reason` 为 `move_failed`），并可能再加一条条目级的 `move_failed`。
- `kanjo disk clean --merged-worktrees [--dry-run] [--yes]`：在给定的 id 之外，选中所有 `merged == true` 的 worktree 条目，照常经过 `blocked` 检查后用 `git worktree remove`（从不加 `--force`，从不删除分支和提交）拆除；`moved` 列出拆除的路径，`freed_bytes` 是释放的字节数。未合并（或无法判断）的 worktree 出现在 `skipped` 里，`reason` 为 `"not_merged"`；被阻止的为 `blocked` 里的原因（`uncommitted_changes` / `active`）；git 拒绝时 `reason` 为 `"worktree_remove_failed"`，并可能附带 `"detail"`（git 的第一行错误信息）。不带 id 也不带 `--merged-worktrees` 时退出码 2。
- `--only-paths -` 从 stdin 读取 dry-run 的 `moved` JSON 路径数组，`--only-paths JSON` 也接受内联数组；只移动数组中仍通过检查的路径，其他候选路径及不再可移动的预览路径以 `changed` 跳过。空数组不移动任何路径。
- `skipped[].reason` 还可能是 `"nothing_to_move"`：目录里除了其他条目之外没有可移动的内容。
- UI 永远不自己删文件，只调用 `kanjo disk clean`，并且先用 `--dry-run` 展示将要移动的内容，用户确认后再带 `--yes` 执行。

## 11. 手机快照 (`kanjo export --mobile`)

`--mobile` 输出同一份报告的精简版，供 iOS 读取；数值和完整导出一致，只去掉体积大或含路径的字段。
顶层只保留 `schema_version`、`generated_at`、`generated_by`、`timezone`、`currency`、`cost_note`、
`quota_windows`、`subscriptions`、`totals`、`projects`、`buckets`、可选的 `perf_by_day` 与 `provider_balances`，并新增：

```jsonc
"mobile": { "trimmed": true, "hidden_project_names": false }
```

- `subscriptions`：保留，但剥离 `account` 字段（保护隐私）。`quota_windows` 只保留文档列出的额度字段，不包含账号标识。
- 项目 `id` 使用当前导出顺序生成的 `project-1`…`project-N`，不包含路径或仓库地址；顺序改变时 id 可能改变。
- 每个项目只保留 `id`、`name`、`cost`、`credits`、`tokens`、`sessions`、`first_active`、`last_active`、`by_agent`、`by_model`、`by_day`、可选的 `by_model_by_day`、`sessions_detail`；去掉 `config`、`paths`、`remote`、`path_missing`、`by_branch`。
- `sessions_detail` 是精简会话：每项只保留 `agent`、`started`、`ended`、`cost`、`credits`、`tokens`（只有 `total`）、`models`；**不含** `id`、`title`、`cwd`、`branch`、`label`、`share`、`attribution`、`subagents`、`by_day`，也不含任何路径或文件名。iOS 端的 Session 解码把这些缺失字段当作可选（`id`/`label` 由 agent 与时间兜底）。
- 模型名（`by_model`、`by_model_by_day`、`sessions_detail[].models` 及 `perf_by_day`）中的路径样式会缩短为不含扩展名的文件名，非路径名原样保留，发生重名时追加 `" (2)"`、`" (3)"`… 以保持各行独立且不合并。
- `buckets`：`unattributed` / `excluded` 保留 Aggregate 字段、可选的 `by_model_by_day` 和同样精简的 `sessions_detail`；`parse_failed` 只留 `sessions`（不含 `files` 路径）。
- `--hide-project-names`（只能和 `--mobile` 一起用）：项目名按 cost 顺序替换为 `Project 1`…`Project N`，`id` 使用上述不依赖项目名的序号，`mobile.hidden_project_names` 为 `true`。顺序不变。精简会话里没有任何字段能暴露项目名、路径或远程地址。
- `--gzip`：把 JSON 以 gzip 压缩后写到 stdout（二进制，无缩进）；`-o` 时写入文件。适合 Mac app 直接上传。
- `--reuse-within SECONDS`：若 `export-last.json` 在最近 `SECONDS` 秒内刚扫描过（且不早于当前时间），即使日志指纹已变化也直接复用其中的报告，不重新扫描；不传该参数时按原指纹规则判断。

## 12. 公开汇总 (`kanjo export --public-summary`)

`--public-summary` 输出面向外部网站公开展示的高层汇总数据（如个人简历网站）；数值基于逐条消息统计，与完整导出用同一套解析、去重、定价逻辑。
计入所有项目与 `unattributed` 桶，**排除 `excluded` 桶**。不包含任何项目名、仓库 remote、文件路径、分支名、会话 id、会话标题或账号邮箱。

### 顶层结构

```jsonc
{
  "schema_version": 1,
  "kind": "kanjo-public-summary",
  "generated_at": "2026-11-09T14:00:00Z",
  "generated_by": "kanjo 0.4.0",
  "timezone": "America/Toronto",
  "currency": "USD",
  "cost_note": "API-equivalent cost estimated from public API prices. Not actual subscription spend.",
  "all_time": Period,
  "months": [Period],      // Period.period = "2026-10"
  "weeks":  [Period]       // Period.period = "2026-W45"，另有 "start": "2026-11-02"
}
```

`Period` 结构：

```jsonc
{
  "period": "2026-10",            // all_time 时为 "all"
  "first_day": "2026-10-01",      // 该时间段内实际有用量的第一天和最后一天
  "last_day": "2026-10-31",
  "tokens": { "input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "total": 0 },
  "cost_usd": 0.0,
  "by_provider": [ { "provider": "anthropic", "label": "Anthropic", "tokens": Tokens, "cost_usd": 0.0, "models": [ { "model": "claude-opus-5.5", "tokens_total": 0, "cost_usd": 0.0 } ] } ],  // 按 tokens.total 降序，models 为该 provider 下 tokens_total 前 5
  "by_agent":    [ { "agent": "claude", "label": "Claude Code", "tokens_total": 0, "cost_usd": 0.0 } ],  // 按 tokens_total 降序
  "top_models":  [ { "model": "claude-opus-5.5", "provider": "anthropic", "tokens_total": 0, "cost_usd": 0.0 } ],  // 前 8 个，按 tokens_total 降序
  "models_used": ["claude-opus-5.5", "gpt-5.5"]  // 该时间段用过的全部模型名，升序；统计不同模型数用它，top_models 有截断
}
```

- 月份和周按导出文档的 `timezone` 划分。周是 ISO 周（周一开始），key 写成 `2026-W45`，同时给出 `start`（周一的 `YYYY-MM-DD`）。
- `months` 包含有数据的所有月份，升序；`weeks` 只保留最近 26 周，升序。
- tokens 用整数，cost 保留 2 位小数。

### 不变量

1. 每个 Period 里：`by_provider` 的 tokens 各字段之和等于 `tokens`；`by_agent` 的 `tokens_total` 之和等于 `tokens.total`；cost 之和与 `cost_usd` 的差不超过 0.01。
2. 所有 `months` 加起来等于 `all_time`（tokens 精确相等，cost 误差不超过 0.01）。
3. 按比例拆分的会话（`split`）在公开汇总里只按原值算一次，不能重复计入。公开汇总不看归属，只看消息本身。
4. 每个 provider 的 `models` 中 `tokens_total` 之和不超过该 provider 的 `tokens.total`。
5. `models_used` 恰好是该时间段 `by_model` 统计到的全部模型，`top_models` 中的模型都在其中。

## 13. 家庭用量汇总 (`kanjo export --family-report`)

`--family-report` 输出用于上报到家庭汇总服务器（`family-server`）的汇总数据。与 `--mobile`、`--public-summary` 互斥。

### 隐私兜底保证

- **严格禁止**：不包含任何会话 id、会话标题、对话内容、项目名、仓库 remote、文件路径、分支名或账号邮箱。
- **禁用字段与模式**：文档中绝对不会出现 `sessions_detail`、`account`、`paths`、`title`、`sessions` 键，也不会出现 `/Users/`、`/home/` 或邮箱格式子串。
- **计划与额度**：`plans` 仅输出各 agent 的档位标签（如 `"Google AI Ultra"`），不包含 `account`（邮箱/姓名）与价格信息；`quota_windows` 输出额度窗口与重置时间。

### 顶层结构

```jsonc
{
  "schema_version": 1,
  "kind": "kanjo-family-report",
  "member_label": "Alice (MacBook)", // 命令行 `--member-label` 指定；未指定时为 null；名字里的邮箱地址把 @ 换成 -（服务器拒收邮箱）
  "device": {                        // 可选；用于区分同一成员名下的多台电脑，聚合时按设备最新上报相加
    "id": "a1b2c3d4e5f60718",        // 16 位小写十六进制；sha256("kanjo-device-v1:" + machine_id + ":" + os_username)[:16]，无系统 ID 时回退到配置目录 device-id
    "name": "MacBook-Pro",           // `--device-name` / `family.device_name` / 短主机名；去 `@`、最多 40 个可打印字符
    "os": "macos"                    // "macos" | "linux" | "windows"
  },
  "generated_at": "2026-11-09T18:00:00Z",
  "timezone": "America/Toronto",
  "generated_by": "kanjo 0.4.0",
  "cost_note": "API-equivalent cost estimated from public API prices. Not actual subscription spend.",
  "scope": {
    "agents": ["antigravity"],         // 纳入统计的 agent 列表；若设为 "all" 则为 ["all"]
    "since": "2026-11-09",             // 统计起始时间（ISO 日期或日期时间，时区按 timezone）；未设置时为 null
    "accounts_filter": 1               // 纳入过滤的账号数量（整数）；未配置账号过滤时为 null。出于隐私考虑，报文中严禁包含账号邮箱明文
  },
  "plans": {
    "antigravity": "Google AI Ultra",
    "claude": "Claude Pro"
  },
  "quota_windows": {
    "antigravity": {
      "weekly_resets_at": "2026-11-14T12:00:00Z",
      "weekly_window_hours": 168,
      "weekly_used_percent": 42.5,
      "five_hour_resets_at": "2026-11-09T22:00:00Z",
      "five_hour_window_hours": 5,
      "five_hour_used_percent": 15.0,
      "source": "live"
    }
  },
  "summary": {
    "all_time": Period,
    "months": [Period],      // Period.period = "2026-10"
    "weeks":  [Period],      // Period.period = "2026-W45"
    "days":   [Period]       // Period.period = "2026-11-09", 最多保留最近 62 天
  }
}
```

- `Period` 结构与公开汇总（第 12 节）完全一致。
- `device`：用于识别上报电脑的脱敏标识（绝不包含原始机器 UUID 或系统用户名）。`id` 为固定 16 位十六进制摘要；`name` 优先取 `--device-name`，其次 `family.device_name`，默认取主机名第一段（`@` 替换为 `-`，最长 40 字符）。
- `days` 包含最近 62 天内有数据的天，`period` 为 `YYYY-MM-DD`，`first_day` 和 `last_day` 均为对应日期。
- `scope`: 汇总统计范围。`agents` 列出纳入统计的 agent（未配置时默认 `["antigravity"]`；值为 `"all"` 时代表全部 agent）；`since` 为统计起始时间（ISO 字符串，未配置时为 `null` 代表无起始下界）；`accounts_filter` 为纳入过滤的 Google 账号数量（整数，未配置账号过滤时为 `null`）。报文全文绝不包含账号邮箱明文。
- **消息级过滤**：仅纳入 `agent` 属于 `scope.agents` 且消息时间戳 `timestamp >= scope.since` 的消息。若配置了账号过滤（`family.accounts`），Antigravity 消息还必须归属于过滤列表中的账号（未知账号/未归属账号消息予以排除）；其他 agent 不受账号过滤影响。在消息级别过滤后再聚合，使 `summary`（all_time/months/weeks/days、by_provider、by_agent、models）均反映过滤后的范围。
- `plans` 与 `quota_windows` 仅保留包含在统计范围中的 agent。若配置了账号过滤，且当前签到的 Antigravity 账号不在过滤列表中，`quota_windows.antigravity` 将被省略，避免描述错误的配额池。

### 不变量

1. `summary` 中的所有 Period 满足第 12 节的不变量规则（tokens 和 cost 的拆分一致性、provider models 上限）。
2. `days` 数组长度不超过 62，按日期升序排列。
3. `weeks` 数组长度不超过 26，按周升序排列。
4. 全文严格通过 `family-server` 的 `validate_report_payload` 校验与 `check_privacy_backstop` 隐私兜底。

---

## 14. Antigravity 账号切换 (`kanjo agy-account`)

登录副本只由 CLI 读写；UI 只调用下面的命令、解析 stdout 上的 JSON。机密不进 argv、日志和输出。

| 命令 | 成功时的输出 |
|---|---|
| `agy-account list --json` | `{"status":"ok","current":"a@x.com"\|null,"running_agy":0\|null,"accounts":[{"email","saved_login","current"}]}` |
| `agy-account sync --json` | `{"status":"ok","synced":bool,"account"?,"reason"?}` |
| `agy-account switch EMAIL --json [--quit-running]` | `{"status":"ok","account","note","running_agy":0\|null,"quit_agy"?}` |
| `agy-account forget EMAIL --json` | `{"status":"ok","account","action":"forgotten"}` |

- 失败时退出码 1，输出 `{"status":"error","message":"…","error"?:"<code>"}`（`message` 是英文说明，UI 按 `error` 本地化）。
- `running_agy` 为 `null` 表示进程列表读不到，**不是 0**。`quit_agy` 只在带 `--quit-running` 时出现。
- 两个平台都有的 `error`：`no_saved_login`、`unsaved_login`（当前登录归属未知且与任何副本都不同，拒绝覆盖）、`agy_still_running`（附 `running_agy`；登录没有改）、`verification_failed`（写后读回不一致，已尝试还原）。
- `agy_still_running` 带 `quit_agy`（只在 Windows）时，表示有这么多会话**已经被结束**，但还有会话没退出、登录没有切换；不带时什么都没改。
- 只在 Windows 出现：`unsupported_storage`、`unrecognized_login`、`login_too_large`、`credential_error`、`agy_list_unavailable`。

### Windows（实验性，默认关闭）

- 只有环境变量 `KANJO_AGY_WINDOWS_SWITCH` 等于 `1` 时启用（UI 的子进程继承即可）。未开启时不读也不写任何凭据，`agy-account` 输出 `{"status":"error","message":"only supported on macOS"}`，`export` 里 `saved_login` 恒为 `false`。
- 存储位置来自第三方资料，**没有在装了 agy 的 Windows 上验证过**：当前登录是普通凭据 `gemini:antigravity`（UserName `antigravity`，内容是 UTF-8 JSON，含 `token.refresh_token`）；副本是 `com.lanshuagent.kanjo.agy-login:<小写邮箱>`。写当前登录时保留它原有的 UserName 和 Persist。
- 不符就拒绝（fail closed）：存在 `%USERPROFILE%\.gemini\antigravity-unified-session` 或凭据 `gemini:antigravity-unified`（两者只看不写不删）→ `unsupported_storage`；当前登录或副本不是上述 JSON → `unrecognized_login`；超过凭据上限 2560 字节 → `login_too_large`；除「不存在」以外的凭据管理器错误 → `credential_error`。
- `--quit-running`：先完成全部拒绝检查再动进程；进程列表读不到 → `agy_list_unavailable`。Windows 无法从外部让控制台程序自行退出，这里是**直接结束** `agy.exe`（等同任务管理器的「结束任务」），UI 在确认框里应说明正在进行中的回复会丢失。
- `running_agy` 和 `--quit-running` 只管当前用户的 `agy.exe`：确认属于别的用户的不算（凭据按用户分开）；属主读不出的仍然算。动手前先给每个目标拿到结束权限，有一个拿不到（管理员身份开的，或别的用户的）就一个都不结束 → `agy_still_running`。
- 和 macOS 一样，设了 `KANJO_DATA_DIR` 而没设 `KANJO_AGY_LOGIN_SYNC` 时，`export` 不自动同步；Windows 上此时连显式的 `agy-account` 命令也不访问凭据管理器。

