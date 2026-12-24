# Kanjo Audit Log & Backlog

> 分支：`family/ui-polish-optional-auth`  
> 最近一次完整审计与更新日期：**2026-12-12**

---

## 待办：Windows 版跟进年度账单分享（记于 2026-12-24）

macOS 版（含 CLI）和 iPhone 版正在做，Windows 版还没动。等 macOS 的 PR 出来后，Windows 按同样的数据字段和文案移植：

- [ ] 年度账单分享图：全年 token（输入、输出、缓存读、缓存写）、按 API 价估算的金额、项目排行、每月柱状图、花得最多的一天、最常用工具、缓存命中、`github.com/mammut001/kanjo`。缺的数据就不显示；记录晚于 1 月 1 日时写实际起始日期。
- [ ] 三种样式：深色、浅色、小票。
- [ ] 每个项目可选算不算进总数；项目名可打码（图上任何地方都不能漏出名字）。
- [ ] 自定义起止日期（含首尾两天）。
- [ ] 模型价格每周自动检查一次（不是每天）；失败时保留上次的价格表，用户自定义价格优先。

另外：iPhone 版去掉了顶部的“快用完了 / 剩余最少”提示（PR #249），Windows 版如有类似的置顶提示一并去掉。

---

## 1. 审计总览（Audit Status Matrix）

| 模块 | 最近检查日期 | 验证方式 | 当前状态 | 说明 |
|---|---|---|---|---|
| **macOS 菜单栏应用 (`ui/`)** | 2026-12-12 | `swift package clean && swift build --build-tests && swift test` | **已修复并通过** | **448 executed, 0 failures, 1 skipped**（`MobileExportE2ETests` 需 `KANJO_E2E_MOBILE_JSON`），**0 编译告警** |
| **Windows C# 应用 (`windows/`)** | 2026-12-12 | 逐行静态编译 / Avalonia 11.3.6 API / 测试断言复核（`Kanjo.Core`、`Kanjo.App`、`Kanjo.Core.Tests` 全量变更） | **已修复（静态核验 0 阻塞），待 Windows CI `dotnet test`** | 已补齐 `Credits` UI 与 `Agents` 独立视图/Tab；本机 macOS 未安装 `dotnet` SDK |
| **本地化 (`Localizable.strings`)** | 2026-12-12 | `python3 scripts/check_l10n.py --quiet-unused` | **无问题（通过）** | `en` / `zh-Hans` / `fr` 全量 key 对齐 |
| **家庭共享服务端 (`family-server/`)** | 2026-12-11 | `python3 -m unittest discover -s tests` + `node --check` + 线上部署实测 | **无问题（已上线 `usage.paytonpei.top`）** | **211/211 通过**；线上 `/healthz`、`302 -> /login`、`/static/settings.js` 均已验证 |
| **CLI 与安装脚本 (`cli/`, `scripts/`)** | 2026-12-11 | `unittest` (`test_family_report`, `test_config_cmd`, `test_public_summary`) + `bash -n` | **无问题（通过）** | **69/69 通过**；Linux / Windows 安装脚本语法与内网 HTTP 过滤边界已核验 |

---

## 2. 已检查无问题项（Verified Clean — 2026-12-11 ~ 2026-12-12）

以下范围在最近审计中确认状态健康，可直接跳过重复排查：

- **macOS 编译与测试基线（2026-12-12）**：`swift package clean && swift build --build-tests` 零告警；448 项测试（包含新增的 `LogWatcherTests`、`CLIDataSourceTimeoutTests`、`KnownPlansDeduplicationTests`、`ReportPanelStateTests`）全部通过。
- **Windows 分支接口、Avalonia API 与本地化对齐（2026-12-12）**：`net10.0`（`ImplicitUsings` + `Nullable`）与 Avalonia 11.3.6 控件签名无编译错误；全部 `L10n.Tr` / `L10n.TrL` / `WindowsL10n.Tr` 键与占位符均对齐 `en`/`zh-Hans`/`fr`；与 `ParityDumpTests`、`ClickFuzzerTests`、`LayoutTests`、`PageRebuildTests`、`SettingsScrollTests`、`DevRouteTests`、`AgentSummaryTests` 等测试夹具的兼容性已完成静态核验。
- **家庭共享服务端安全与鉴权边界（2026-12-11）**：
  - `google` / `token` / `none` 三种鉴权模式、Cookie `Secure`/`__Host-` 局域网自适应、CSRF 校验、`EXPECTED_CSP` / `TIGHT_CSP` 保持完整（`test_auth.py`、`test_optional_modes.py`、`test_settings_members.py` 通过）。
  - Web `/settings` 成员与一次性上报 Token 管理无直出日志/URL 泄漏（`Cache-Control: no-store`）。
- **CLI 与客户端内网策略（2026-12-11）**：`all,-antigravity` 排除语法、`by_agent[*].models` 上报脱敏、私有内网 / Tailscale HTTP 放行与公网明文 HTTP / 十六进制 IP 拦截逻辑均通过单测。

---

## 3. 本次审计发现并已修复的问题（Fixed on 2026-12-11 ~ 2026-12-12）

### macOS (`ui/`)
- **P0 — `DayChart` 柱间悬停与固定侧边卡显示陈旧数据**：为 `HoverCardPayload` 增加 `contentKey` 与 `hoverCardRevision` 并纳入 `==` 比较；`DayChart` 非路由 ID 按 `c.day` 区分（[HoverCard.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/Components/HoverCard.swift)、[DayChart.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/Components/DayChart.swift)）。
- **P0 — `SideCardHost` 视图更新期间同步修改 `@State`**：将 `previous.onHoverClosed?()` 推迟至 `DispatchQueue.main.async`，避免 `"Modifying state during view update"` 与双行同时 `isShowing == true`；同时修复宽限定时器提前退出导致悬停卡卡住的问题（[SideCardHost.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/Components/SideCardHost.swift)）。
- **P0 — `CLIDataSource.run` 超时挂起与 `Data` 数据竞争**：超时改为终止整个进程树（`SIGTERM` → 1s 宽限 → `SIGKILL`），且仅在管道读取 `DispatchGroup` 结束后读取 `outData`/`errData`（[CLIDataSource.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/KanjoCore/Data/CLIDataSource.swift)，新增 [CLIDataSourceTimeoutTests.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Tests/KanjoTests/CLIDataSourceTimeoutTests.swift)）。
- **P0 — 打开设置时 31 次并发拉取 `knownPlans` 惊群与静态缓存竞争**：在 `ReportStore` 增加 `@MainActor KnownPlansLoader` 进行并发去重，并用 `NSLock` 保护 `ConfigDataSource` 静态缓存（[ReportStore.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Store/ReportStore.swift)、[ConfigCommand.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/KanjoCore/Data/ConfigCommand.swift)，新增 [KnownPlansDeduplicationTests.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Tests/KanjoTests/KnownPlansDeduplicationTests.swift)）。
- **P0 — 磁盘清理完成卡「Done」按钮被裁剪**：将完成态 `planBody` + `skippedList` 包入 `ScrollView` + `maxHeight: 320`（[DiskView.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/DiskView.swift)）。
- **P0 — Sparkle 检查更新旋转动画刚启动即停止**：`canCheckForUpdates` 监听仅在值为 `true` 时重置 `isChecking = false`（[UpdateController.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/UpdateController.swift)）。
- **P0 — Antigravity 切号兜底命令未转义邮箱参数**：改为使用 `DiskCommand.shellWord(email)`；将 `pgrep` 检测移出主线程，弹窗前调用 `NSApp.activate`（[HoverCard.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/Components/HoverCard.swift)）。
- **P0 — 家庭统计范围选择器保存期回弹与静默吞错**：在 `store.report` 更新时同步核销 `pendingFamilyScopeChoice`、暴露内联保存错误提示、修复 `DatePicker` 默认日期抖动、提升 `RangeContext` 计算到 `body` 顶部，并将 `QuotaResetSettingsRow.weekdays` 改为动态计算属性（[SettingsView.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/SettingsView.swift)）。
- **P1/P2 — 性能、线程安全、Keychain、`LogWatcher` 与全 5 处编译告警清理**：
  - 将 `CloudSyncStore.performSync` 的 gzip/JSON/SHA256/`Host.current()`/临时文件 I/O 移入后台 `Task.detached`（[CloudSync.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/CloudSync.swift)、[SnapshotRecord.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/KanjoCore/SnapshotRecord.swift)）。
  - 修复 `ReportStore` 切范围竞态与 `UserDefaults` 回退触发无谓重刷的问题（[ReportStore.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Store/ReportStore.swift)、[ReportPanelState.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/KanjoCore/ReportPanelState.swift)）。
  - **（2026-12-12）`LogWatcher` 移出 MainActor**：将 `FileManager.default.fileExists` 路径过滤与 `FSEventStreamCreate` / `FSEventStreamStart` 移至串行派发队列并通过代际状态对象防竞态泄漏（[LogWatcher.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/KanjoCore/Data/LogWatcher.swift)，新增 6 项单测 [LogWatcherTests.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Tests/KanjoTests/LogWatcherTests.swift)）。
  - 缓存 `Mosaic` 的 `Treemap.layout` 与文本测量；提升 `ProjectDetailView` 索引与分支分组；修复 `HoverCard` 滚动帧无效重绘与多处 `.accessibilityLabel` / 货币符号 / 局部文本（[Mosaic.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/Components/Mosaic.swift)、[ProjectDetailView.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/ProjectDetailView.swift)、[MenuPanelView.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/Kanjo/Views/MenuPanelView.swift)）。
  - Keychain `saveToken` 改为 `SecItemUpdate` 优先（[FamilyTokenKeychain.swift](file:///Users/dogecoin/Documents/GitHub/token-usage/ui/Sources/KanjoCore/FamilyTokenKeychain.swift)）；消除 `QuotaWindow` Swift 6 `Sendable` 等全部 5 个编译告警。

### Windows (`windows/`)
- **P0 — 修复预期必然失败的 CI 单测**：更新 `FamilyTokenPromptTests.TestReportNowFollowsTheServerUrlField` 占位符匹配并补全内网 HTTP/错误提示断言（[FamilyTokenPromptTests.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/tests/Kanjo.Core.Tests/FamilyTokenPromptTests.cs)）。
- **P0 — 修复总览与项目详情所有展开/折叠按钮失效**：将 `_showHidden`、`_showAllModels`、`_modelsExpanded`、`_branchesExpanded`、`_showLocations`、`_showTemporary` 改为原地重建页面（不再触发 `PanelView.Rebuild()` 重置状态），并修复 `ProjectDetailPage.ModelsSection` 切片逻辑（[OverviewPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/OverviewPage.cs)、[ProjectDetailPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/ProjectDetailPage.cs)、[PageRebuildTests.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/tests/Kanjo.Core.Tests/PageRebuildTests.cs)）。
- **P0 — 修复原始 Key `"context.show_in_explorer"` 外露及磁盘提示文案**：改用 `WindowsL10n.Tr(...)` 并同步 `ClickFuzzerTests`（[OverviewPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/OverviewPage.cs)、[DiskPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/DiskPage.cs)、[ClickFuzzerTests.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/tests/Kanjo.Core.Tests/ClickFuzzerTests.cs)）。
- **P0 — 修复并发竞争与资源泄漏**：
  - `AppServices.ReconcilePendingAccountPlans` 全程加锁（[AppServices.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/AppServices.cs)）。
  - `HoverLayer` 卸载时清理 `_registered` 防止内存泄漏，并在 `Hide()` 停止计时器；`PanelView.Detach()` 停止 `_shareTimer` 并置空静态 `HoverLayer.Current`（[HoverLayer.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Theme/HoverLayer.cs)、[PanelView.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/PanelView.cs)）。
  - `ReportActivity.TryBegin()` 原子防重入；`DiskStore` 异常隔离与 `finally` 复位；`BackgroundRefresh` `TimerHandle.TryComplete()` + 休眠/省电校验；`WindowsPowerMonitor` 加锁防泄漏；`TrayIconFactory` 释放 `RenderTargetBitmap` 并按状态缓存 `WindowIcon`（[ReportStores.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.Core/ReportStores.cs)、[DiskStore.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.Core/DiskStore.cs)、[BackgroundRefresh.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.Core/BackgroundRefresh.cs)、[PowerMonitor.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.Core/PowerMonitor.cs)、[TrayIconFactory.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/TrayIconFactory.cs)）。
- **P1/P2 — 托盘/主题/设置体验及 macOS 1:1 功能对齐（2026-12-12 补齐）**：
  - **（2026-12-12）Windows `Agents` 独立视图与切换栏**：端到端移植 `AgentSummary`、`PanelViewMode`（`Projects | Agents` 分段切换）、`AppRoute.Agents` 与 `AgentsPage`（比例条、品牌色圆点、20 格配额条、模型与项目归属、Antigravity 账号拆分、Credits 与缓存命中率），并补齐 `AgentSummaryTests` 与 `PageRebuildTests`（[AgentSummary.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.Core/AgentSummary.cs)、[AgentsPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/AgentsPage.cs)、[PanelView.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/PanelView.cs)、[AgentSummaryTests.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/tests/Kanjo.Core.Tests/AgentSummaryTests.cs)）。
  - **（2026-12-12）Windows 全链路 `Credits` 展示**：在 `OverviewPage`（Hero、项目行、模型排行、未归属/排除桶）、`ProjectDetailPage`（头部、Agent 摘要、模型明细 `Credits` 列）、`BucketDetailPage` 与 `SessionList` 接入 `Credits` 展示与悬停说明，补齐 `LayoutTests` 正反例测试（[OverviewPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/OverviewPage.cs)、[ProjectDetailPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/ProjectDetailPage.cs)、[BucketDetailPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/BucketDetailPage.cs)、[SessionList.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/SessionList.cs)、[LayoutTests.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/tests/Kanjo.Core.Tests/LayoutTests.cs)）。
  - 修复托盘点击收起后立刻重开（250ms 防抖）、多屏任务栏定位、取消 `OnOpened` 冗余全量重建、语言切换刷新托盘菜单、跟随系统深浅主题实时切换（`IPlatformSettings.ColorValuesChanged`）、滑入动效改用 `TransformOperationsTransition`（[PanelWindow.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/PanelWindow.cs)、[TrayController.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/TrayController.cs)、[Appearance.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Theme/Appearance.cs)、[Motion.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Theme/Motion.cs)）。
  - Core 层补齐托盘 `" tok"` 单位（[Schedulers.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.Core/Schedulers.cs)），`OverviewPage` 将「项目」移至「订阅价值」上方（[OverviewPage.cs](file:///Users/dogecoin/Documents/GitHub/token-usage/windows/src/Kanjo.App/Views/OverviewPage.cs)），修复 `SettingsPage.cs` 范围选择竞态、失焦状态刷新与 `AgentLabels()` 重复分配，并修复 `BucketDetailPage.cs` `Process` 句柄与 `AppSettings.cs` `JsonSerializerOptions` 缓存。

---

## 4. 待办 Backlog（Open Items — 外部动作 / 人工确认）

| 优先级 | 发现日期 | 模块 | 待办事项与接手起点 |
|---|---|---|---|
| **P1** | 2026-12-12 | 发布与分支管理 | **Push `family/ui-polish-optional-auth` 并提 PR / 本地打包**：推送当前分支到 GitHub 开 PR，可自动触发 Windows CI 实测全部 C# 改动；合并后按需为本地 macOS 重新打包安装桌面应用。 |
| **P1** | 2026-12-12 | Windows CI | **执行 `dotnet test`**：在 GitHub Actions 或已安装 `.NET 10 SDK` 的 Windows 环境运行 `dotnet test`，实测 `Kanjo.Core.Tests`（含新增 `AgentSummaryTests` 与 `Credits` / `PageRebuild` / `Appearance` 用例）。 |
| **P2** | 2026-12-12 | iOS / macOS E2E | **可选端到端导出校验**：设置 `KANJO_E2E_MOBILE_JSON` 后运行 `MobileExportE2ETests.testMobileExportDecodesViaKanjoCore`（当前跳过）。 |
| **P2** | 2026-12-11 | 遗留 worktree | **清理确认**：工作目录旁仍保留 `/Users/dogecoin/Documents/GitHub/kanjo-overview-layout`（含 12 月 9 日旧版 `SettingsView.swift` 未提交重构草稿），确认不再需要后可 `git worktree remove --force`。 |
