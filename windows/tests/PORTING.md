# 移植对照（Swift → C#）

`ui/Tests/KanjoTests/*.swift` 里的每个测试文件在 `windows/tests/Kanjo.Core.Tests/` 都有一份同名 C# 文件，
测试方法名用 PascalCase（`testFooBar` → `TestFooBar`）。下面是逐一对照与跳过说明。

## 逐文件对照

| Swift（ui/Tests/KanjoTests） | C#（windows/tests/Kanjo.Core.Tests） | Swift 用例数 | C# 用例数 | 备注 |
|---|---|---|---|---|
| `AgentColorsTests.swift` | `AgentColorsTests.cs` | 4 | 5 | 新增「未知 agent 回退中性色」 |
| `AppDefaultsTests.swift` | `AppDefaultsTests.cs` | 11 | 11 | UserDefaults → JSON 设置文件 |
| `ConfigCommandTests.swift` | `ConfigCommandTests.cs` | 7 | 7 | 命令前缀改成 `python.exe` / `C:\…` |
| `DecodingTests.swift` | `DecodingTests.cs` | 24 | 23 | `testCLIDataSourceReadsStdout` / `testCLIDataSourceReportsFailure` 移到 `CliRunnerTests.cs`（同名方法）；`testCLIDataSource*` 里用 `cat` 的部分改成假 python 脚本 |
| `DiskTests.swift` | `DiskTests.cs` | 16 | 16 | |
| `FamilyReportMigrationTests.swift` | `FamilyReportMigrationTests.cs` | 6 | 4 | UserDefaults suite → 内存 `AppSettings`；状态计算的两条用例合并进 `FamilyReportScheduleTests.cs` |
| `FamilyReportScheduleTests.swift` | `FamilyReportScheduleTests.cs` | 10 | 11 | 吸收 `testFamilyReportStatusCalculation` |
| `FirstScanHintTests.swift` | `FirstScanHintTests.cs` | 8 | 8 | |
| `FormattingTests.swift` | `FormattingTests.cs` | 11 | 11 | |
| `HeatStripTests.swift` | `HeatStripTests.cs` | 15 | 15 | |
| `HoverCardLayoutTests.swift` | `HoverCardLayoutTests.cs` | 6 | 6 | CGRect/CGSize → 自带的 `HoverRect` / `HoverSize` |
| `KnownPlanTests.swift` | `KnownPlanTests.cs` | 5 | 6 | 新增 fallback 档位覆盖检查 |
| `LocalizationTests.swift` | `LocalizationTests.cs` | 9 | 11 | 新增 `.strings` 解析器与 printf→.NET 格式转换；Bundle 相关用例换成目录查找 |
| `ModelAggregationTests.swift` | `ModelAggregationTests.cs` | 5 | 6 | 新增最大余额法精确性检查 |
| `PathKindsTests.swift` | `PathKindsTests.cs` | 3 | 4 | 新增 Windows 临时目录（`%TEMP%`、`%LOCALAPPDATA%\Temp`）与盘符路径 |
| `ProjectPrefsTests.swift` | `ProjectPrefsTests.cs` | 4 | 4 | |
| `PublishScheduleTests.swift` | `PublishScheduleTests.cs` | 9 | 9 | |
| `RangeCaptionTests.swift` | `RangeCaptionTests.cs` | 11 | 12 | 新增「caption 走 report 与走 spec 结果一致」 |
| `RefreshSchedulerTests.swift` | `RefreshSchedulerTests.cs` | 9 | 9 | |
| `SubscriptionOrderTests.swift` | `SubscriptionOrderTests.cs` | 6 | 6 | |
| `SubscriptionTests.swift` | `SubscriptionTests.cs` | 14 | 14 | |
| `SnapshotRecordTests.swift` | `SnapshotRecordTests.cs` | 17 | 7 | gzip / 内容哈希 / 识别码 / 设备 ID / 导出参数；其余见下面的跳过表 |
| `SyncFingerprintTests.swift` | `SyncFingerprintTests.cs` | 2 | 3 | 新增周次数与余额也进指纹 |
| `TemporaryProjectsTests.swift` | `TemporaryProjectsTests.cs` | 5 | 11 | 新增 Windows 路径用例（反斜杠、盘符、大小写、UNC、置顶不分大小写） |
| `TimeRangeTests.swift` | `TimeRangeTests.cs` | 23 | 23 | |
| `TooltipBuilderTests.swift` | `TooltipBuilderTests.cs` | 11 | 11 | |
| `TreemapTests.swift` | `TreemapTests.cs` | 12 | 12 | CGRect → `TreemapRect` |
| `ShareSummaryTests.swift` | `ShareSummaryTests.cs` | 4 | 4 | agent 行对照内联了 Mac `AgentSummary` 的花费 / token 汇总（Windows 没有完整的 AgentSummary 类型） |

C# 额外的文件（Swift 里没有对应测试文件的纯新增覆盖）：

| 文件 | 覆盖 |
|---|---|
| `SettingsStoreTests.cs` | JSON 设置文件的读写、类型容错、suite 隔离、时间戳 |
| `CliRunnerTests.cs` | 进程直连（不经 shell）、参数 / 工作目录 / 环境变量、stdin 关闭、超时杀进程、空输出、CLI 目录与 Python 查找顺序 |
| `TrayTooltipTests.cs` | Windows 托盘 tooltip（`Kanjo · $3,057 · 30d`）与状态 |
| `DevRouteTests.cs` | `--route` 解析（含需要报告才能解析的取值、索引越界、订阅编辑路由、悬停锚点） |
| `DiskSelectionTests.cs` | 磁盘可选条目、选择集与失效条目、清理计划分组（整条目 vs 子路径、最深的条目优先、报告顺序、Other 分组）、`DiskReportState` 状态机、Older than 档位与 caption、扫描时间文案、`DiskStore` 文件源拒绝清理 |
| `SettingsValidationTests.cs` | 订阅编辑表单校验与字段计算（计划必填 / 价格必填 / 非法价格 / 已知档位用标价 / 覆盖价 / 自定义档位 / 续费日越界）、菜单标题、选择回填、`config` 参数顺序、agent 列表顺序、家庭范围文案、额度重置取值、Windows 专属文案覆盖（三语）、凭据存储假实现与 `ReportActivity` |
| `RefreshEngineTests.cs` | 文件事件 → 防抖 / 最大等待 / 刷新中合并、兜底定时器取值与重排、睡眠 / 唤醒 / 节电模式、面板打开只在过期时刷、用户刷新取消待触发任务、监听器重建 |
| `ReportStoresTests.cs` | 发布 / 家庭上报的命令行参数、令牌只走环境变量、`pushed` / `unchanged` / `sent` / `error` / 非 0 退出 / 超时的结果解析、状态文案与持久化、调度（退避与间隔）不满足时不发 |
| `SingleInstanceTests.cs` | 主实例监听、第二实例发送激活、启动瞬间的激活请求补发、假传输层与命名（真实实现只验证名字生成与 Mutex 互斥） |
| `LogWatchPathsTests.cs` | 只有 CLI 数据源且没有 `--data` 才监听、`paths --json` 跨 agent 去重（Windows 路径忽略大小写）、过滤不存在的目录 |
| `FileSystemLogWatcherTests.cs` | 真实 `FileSystemWatcher`：缺失目录不建监听、写文件会触发回调、释放后不再触发 |
| `AppServicesBackgroundTests.cs` | 后台接线：刷新保留上一份报告、用量刷新不扫磁盘、启动读磁盘缓存、文件来源 / `--data` 不挂监听、兜底定时器跟着设置、电源事件到达调度器、截图模式静止、`ApplySettings` 重排 |
| `ShareImageRenderTests.cs` | 分享图离屏渲染出非空 PNG（宽 1280、有像素），以及非 Windows 上剪贴板返回 false |
| `CloudKitWebClientTests.cs` | CloudKit Web Services（假 `HttpMessageHandler`，`CloudKitFake.cs`）：请求形状、单次令牌换发与排队、错误归类、没有 API token 不发任何请求、DPAPI 令牌文件 |
| `CloudSyncStoreTests.cs` | iCloud 同步状态机（Mac 的 `CloudSyncStore`）：开关、15 分钟节流、按内容去重、合并排队中的报告、限流退避、掉登录、账户识别码；Windows 多出的「确认账户码之后才导出和上传」、上传途中换账户就停 |
| `MobileExportTests.cs` | 手机快照导出按字节收 stdout（内置与自定义命令）、真实 CLI 在临时目录里导出并解码 |
| `CloudSignInTests.cs` | 浏览器登录：只认用户发起、没过期、没用过的回调，其它链接忽略；没有 API token / 预览模式不登录；注册、浏览器、网络失败的提示；回调启动参数；单实例管道带回调地址。注册表和浏览器是假的 |
| `CloudSyncSettingsUiTests.cs` | 设置里的 iCloud 一节：没 token 只有说明；开关 → 登录 → 确认 → 上传 → 退出；刷新成功后只在确认过账户时上传 |

iCloud 这几组全部对着假服务器（`CloudKitFake.cs`）跑，从没请求过 Apple；真实的回复形状没有验证过。

## 跳过的 Mac 专属用例

| Swift 用例 | 原因 |
|---|---|
| `PythonCheckTests.testMissingToolsDiagnostic` | 检查 Xcode Command Line Tools（`xcode-select`）；Windows 版内置 Python，不需要这一步。对应的 Windows 行为（内置 Python → `py -3` → PATH）由 `CliRunnerTests.TestPythonLookupOrder` / `TestCliDirectoryLookupOrder` 覆盖。 |
| `SnapshotRecordTests.testMakeRecordUsesCustomRecordNameOrDefaultsToDeviceID` | `CKRecord` 构造；Windows 走 CloudKit Web Services，两个记录名由 `CloudKitWebClientTests.SaveSnapshotRequestShapes` 覆盖。 |
| `SnapshotRecordTests.testFieldDictionaryRoundTrip` / `testParseRejectsMissingFields` | 记录读取是手机端的事，Windows 只上传。 |
| `SnapshotRecordTests.testNewestPicksLatestGeneratedAt` / `testNewestTieBreaksDeterministically` | 同上。 |
| `SnapshotRecordTests.testMobileSnapshotDecodesWithoutFullExportFields` | **未跳过**：等价用例是 `DecodingTests.TestSlimMobileSessionsDecode` + `TestMissingSubscriptionsDecodesAsNil`（手机快照的字段缺失语义已在解码层覆盖）。 |
| `SnapshotRecordTests.testSplitPayload*`（4 条） | iCloud 键值存储（KVS）的分片；Web Services 写不了 KVS，Windows 没有这条通道。 |
| `FamilyTokenKeychain`（`MockFamilyTokenStorage` 那部分） | macOS Keychain；Windows 版用凭据管理器（`WindowsCredentialFamilyTokenStorage`，非 Windows 开发运行退回内存实现）。等价的假实现用例是 `SettingsValidationTests.TestInMemoryTokenStorage` / `TestCredentialStorageFallsBackOffWindows`。 |
| `RefreshSchedulerTests` 之外的 FSEvents / `NSWorkspace` 相关行为 | Mac 的 `LogWatcher` 直接包了 CoreServices 的 `FSEventStream`，没有单元测试；Windows 版把监听器抽象成 `ILogWatcherFactory`，`RefreshEngineTests` 用假实现验证防抖链路，`FileSystemLogWatcherTests` 用临时目录验证真实的 `FileSystemWatcher`。电源事件同理（`FakePowerMonitor` + `WindowsPowerMonitor.QueryLowPowerMode` 的守卫）。 |

`KanjoTestCase.swift` 没有测试用例；对应的是 `KanjoTestCase.cs`（每个测试强制英文 + 隔离内存设置）。
