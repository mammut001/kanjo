namespace Kanjo.Core;

/// <summary>设置的键与默认值，与 Mac 版 `SettingsKeys.swift` 完全一致（同一套 key，同一个 JSON 文件里的字段名）。</summary>
public static class SettingsKeys
{
    public const string AppLanguage = "appLanguage";

    /// <summary>
    /// 明暗外观（dark / light / system）。**Windows 专有键**：macOS 版不读它，永远跟随系统。
    /// 同一个 settings.json 里多一个字段对 Mac 无害（它只读自己认识的 key）。
    /// </summary>
    public const string Appearance = "appearance";
    /// <summary>欢迎窗口已经展示过（或者是老用户，不用再展示）。</summary>
    public const string WelcomeShown = "welcomeShown";
    public const string SourceKind = "sourceKind";
    public const string FilePath = "filePath";
    public const string CliCommand = "cliCommand";
    /// <summary>见 <see cref="CustomCliCommand.SetAsideStoredCommand"/>。**Windows 专有键**。</summary>
    public const string CliCommandBeforeUpgrade = "cliCommandBeforeUpgrade";
    public const string CliCommandMigrationDone = "cliCommandMigrationDone";
    public const string CliWorkingDirectory = "cliWorkingDirectory";
    public const string RefreshMinutes = "refreshMinutes";
    public const string BackgroundRefreshSeconds = "backgroundRefreshSeconds";
    public const string ShowAmountInMenuBar = "showAmountInMenuBar";
    public const string ShowRangeInMenuBar = "showRangeInMenuBar";

    /// <summary>自动检查更新（默认开）和上次检查时间。**Windows 专有键**：Mac 版由 Sparkle 自己记。</summary>
    public const string AutomaticUpdateChecks = "automaticUpdateChecks";
    public const string UpdateLastCheckedAt = "updateLastCheckedAt";
    public const string MenuBarMode = "menuBarMode";
    public const string HiddenProjects = "hiddenProjects";
    public const string PinnedProjects = "pinnedProjects";
    public const string PanelViewMode = "panelViewMode";
    public const string TimeRange = "timeRange";
    /// <summary>上次用的自选日期（<see cref="CustomRange.Raw"/>）。</summary>
    public const string LastCustomRange = "lastCustomRange";
    /// <summary>年度账单：样式（dark / light / receipt）。</summary>
    public const string RecapStyle = "recapStyle";
    /// <summary>年度账单：显示前几个项目（1…10）。</summary>
    public const string RecapTopCount = "recapTopCount";
    public const string RecapMaskNames = "recapMaskNames";
    /// <summary>年度账单：不算进账单的项目 id，换行分隔。</summary>
    public const string RecapExcluded = "recapExcludedProjects";
    /// <summary>年度账单：面板里隐藏、但用户勾进账单的项目 id，换行分隔。</summary>
    public const string RecapIncludedHidden = "recapIncludedHiddenProjects";
    public const string RecapExcludeUnassigned = "recapExcludeUnassigned";
    public const string RenewalNudgeDismissed = "renewalNudgeDismissed";
    public const string SubscriptionOrder = "subscriptionOrder";
    public const string CloudSyncEnabled = "cloudSyncEnabled";
    public const string CloudSyncHideProjectNames = "cloudSyncHideProjectNames";
    public const string CloudSyncDeviceID = "cloudSyncDeviceID";
    public const string CloudSyncLastUploadHash = "cloudSyncLastUploadHash";
    public const string CloudSyncLastFingerprint = "cloudSyncLastFingerprint";
    public const string CloudSyncLastUploadedAt = "cloudSyncLastUploadedAt";
    /// <summary>Windows 独有：登录后用户核对并确认过的 iCloud 账户识别码；没有它不上传。</summary>
    public const string CloudSyncConfirmedAccount = "cloudSyncConfirmedAccount";
    public const string PublishEnabled = "publishEnabled";
    public const string PublishFrequency = "publishFrequency";
    public const string PublishRepoPath = "publishRepoPath";
    public const string PublishFilePath = "publishFilePath";
    public const string PublishBranch = "publishBranch";
    public const string PublishLastAttemptAt = "publishLastAttemptAt";
    public const string PublishLastSuccessAt = "publishLastSuccessAt";
    public const string PublishLastResult = "publishLastResult";
    public const string FamilyReportEnabled = "familyReportEnabled";
    public const string FamilyReportMode = "familyReportMode";
    public const string FamilyReportUrl = "familyReportURL";
    public const string FamilyReportMemberLabel = "familyReportMemberLabel";
    public const string FamilyReportLastAttemptAt = "familyReportLastAttemptAt";
    public const string FamilyReportLastSuccessAt = "familyReportLastSuccessAt";
    public const string FamilyReportLastResult = "familyReportLastResult";
    public const string FamilyReportMigrationDone = "familyReportMigrationDone";
    /// <summary>自动清理已合并的 worktree（Disk 页开关，默认关闭）。</summary>
    public const string DiskAutoCleanMergedWorktrees = "diskAutoCleanMergedWorktrees";
}

/// <summary>设置的默认值（和 Mac 版 @AppStorage 的初始值一致）。</summary>
public static class SettingsDefaults
{
    public const string AppLanguage = "system";

    /// <summary>Windows 默认深色（用户偏好；Mac 版仍跟随系统）。</summary>
    public const string Appearance = "dark";
    public const string FilePath = "";
    public const string CliWorkingDirectory = "";
    public const int RefreshMinutes = 30;
    public const bool ShowAmountInMenuBar = true;
    public const string MenuBarMode = "cost";
    public const string HiddenProjects = "";
    public const string PinnedProjects = "";
    public const string PanelViewMode = "projects";
    public const string TimeRange = "all";
    public const string LastCustomRange = "";
    public const string RecapStyle = "dark";
    public const int RecapTopCount = 5;
    public const bool RecapMaskNames = false;
    public const string RecapExcluded = "";
    public const string RecapIncludedHidden = "";
    public const bool RecapExcludeUnassigned = false;
    public const string RenewalNudgeDismissed = "";
    public const string SubscriptionOrder = "";
    public const bool CloudSyncEnabled = false;
    public const bool CloudSyncHideProjectNames = false;
    public const bool PublishEnabled = false;
    public const string PublishFrequency = "weekly";
    public const string PublishRepoPath = "";
    public const string PublishFilePath = "src/data/token-usage.json";
    public const string PublishBranch = "main";
    public const bool FamilyReportEnabled = false;
    public const string FamilyReportMode = "join";
    public const string FamilyReportUrl = "";
    public const string FamilyReportMemberLabel = "";
}

public enum PublishFrequency
{
    Daily,
    Weekly,
    Monthly,
}

public static class PublishFrequencies
{
    public static PublishFrequency? Parse(string? raw) => raw switch
    {
        "daily" => PublishFrequency.Daily,
        "weekly" => PublishFrequency.Weekly,
        "monthly" => PublishFrequency.Monthly,
        _ => null,
    };

    public static string RawValue(this PublishFrequency f) => f switch
    {
        PublishFrequency.Daily => "daily",
        PublishFrequency.Weekly => "weekly",
        PublishFrequency.Monthly => "monthly",
        _ => "weekly",
    };

    public static string Label(this PublishFrequency f) => f switch
    {
        PublishFrequency.Daily => L10n.Tr("settings.publish.frequency.daily"),
        PublishFrequency.Weekly => L10n.Tr("settings.publish.frequency.weekly"),
        _ => L10n.Tr("settings.publish.frequency.monthly"),
    };

    public static IReadOnlyList<PublishFrequency> All { get; } =
        [PublishFrequency.Daily, PublishFrequency.Weekly, PublishFrequency.Monthly];
}

public enum SourceKind
{
    File,
    Cli,
}

public static class SourceKinds
{
    public static SourceKind? Parse(string? raw) => raw switch
    {
        "file" => SourceKind.File,
        "cli" => SourceKind.Cli,
        _ => null,
    };

    public static string RawValue(this SourceKind k) => k == SourceKind.File ? "file" : "cli";

    public static string Label(this SourceKind k) =>
        k == SourceKind.File ? L10n.Tr("settings.source.file") : L10n.Tr("settings.source.cli");

    public static IReadOnlyList<SourceKind> All { get; } = [SourceKind.File, SourceKind.Cli];
}

public enum MenuBarMode
{
    Cost,
    Tokens,
}

public static class MenuBarModes
{
    public static MenuBarMode? Parse(string? raw) => raw switch
    {
        "cost" => MenuBarMode.Cost,
        "tokens" => MenuBarMode.Tokens,
        _ => null,
    };

    public static string RawValue(this MenuBarMode m) => m == MenuBarMode.Cost ? "cost" : "tokens";

    public static string Label(this MenuBarMode m) =>
        m == MenuBarMode.Cost ? L10n.Tr("settings.menubar.cost") : L10n.Tr("settings.menubar.tokens");

    public static IReadOnlyList<MenuBarMode> All { get; } = [MenuBarMode.Cost, MenuBarMode.Tokens];
}

/// <summary>面板主视图模式：项目列表或 Agent 列表。</summary>
public enum PanelViewMode
{
    Projects,
    Agents,
}

public static class PanelViewModes
{
    public static PanelViewMode? Parse(string? raw) => raw switch
    {
        "projects" => PanelViewMode.Projects,
        "agents" => PanelViewMode.Agents,
        _ => null,
    };

    public static string RawValue(this PanelViewMode m) => m == PanelViewMode.Agents ? "agents" : "projects";

    public static string Label(this PanelViewMode m) =>
        m == PanelViewMode.Agents ? L10n.Tr("view_mode.agents") : L10n.Tr("view_mode.projects");

    public static IReadOnlyList<PanelViewMode> All { get; } = [PanelViewMode.Projects, PanelViewMode.Agents];
}

public enum AppLanguage
{
    System,
    En,
    ZhHans,
    Fr,
    Ja,
    De,
    Es,
    Hi,
}

public static class AppLanguages
{
    public static AppLanguage? Parse(string? raw) => raw switch
    {
        "system" => AppLanguage.System,
        "en" => AppLanguage.En,
        "zh-Hans" => AppLanguage.ZhHans,
        "fr" => AppLanguage.Fr,
        "ja" => AppLanguage.Ja,
        "de" => AppLanguage.De,
        "es" => AppLanguage.Es,
        "hi" => AppLanguage.Hi,
        _ => null,
    };
    public static string RawValue(this AppLanguage l) => l switch
    {
        AppLanguage.System => "system",
        AppLanguage.En => "en",
        AppLanguage.ZhHans => "zh-Hans",
        AppLanguage.Fr => "fr",
        AppLanguage.Ja => "ja",
        AppLanguage.De => "de",
        AppLanguage.Es => "es",
        AppLanguage.Hi => "hi",
        _ => "fr",
    };

    /// <summary>在语言切换器中显示的名字（各语言使用其母语名称）。</summary>
    public static string DisplayName(this AppLanguage l) => l switch
    {
        AppLanguage.System => L10n.Tr("settings.language.system"),
        AppLanguage.En => "English",
        AppLanguage.ZhHans => "简体中文",
        AppLanguage.Fr => "Français",
        AppLanguage.Ja => "日本語",
        AppLanguage.De => "Deutsch",
        AppLanguage.Es => "Español",
        AppLanguage.Hi => "हिन्दी",
        _ => "English",
    };

    public static IReadOnlyList<AppLanguage> All { get; } =
        [AppLanguage.System, AppLanguage.En, AppLanguage.ZhHans, AppLanguage.Fr, AppLanguage.Ja, AppLanguage.De, AppLanguage.Es, AppLanguage.Hi];
}

/// <summary>
/// 明暗外观。**只有 Windows 版用**：macOS 版不读这个键，永远跟随系统。
/// Dark 是默认值（用户偏好深色）。
/// </summary>
public enum AppearanceChoice
{
    Dark,
    Light,
    System,
}

public static class AppearanceChoices
{
    public static AppearanceChoice? Parse(string? raw) => raw switch
    {
        "dark" => AppearanceChoice.Dark,
        "light" => AppearanceChoice.Light,
        "system" => AppearanceChoice.System,
        _ => null,
    };

    public static string RawValue(this AppearanceChoice a) => a switch
    {
        AppearanceChoice.Light => "light",
        AppearanceChoice.System => "system",
        _ => "dark",
    };

    /// <summary>设置值规范化：缺省 / 无法识别都按 Dark（新装默认深色）。</summary>
    public static string Normalize(string? raw) =>
        Parse(raw) is { } parsed ? parsed.RawValue() : SettingsDefaults.Appearance;

    public static string Label(this AppearanceChoice a) => WindowsL10n.Tr(a switch
    {
        AppearanceChoice.Light => "settings.appearance.light",
        AppearanceChoice.System => "settings.appearance.system",
        _ => "settings.appearance.dark",
    });

    public static IReadOnlyList<AppearanceChoice> All { get; } =
        [AppearanceChoice.Dark, AppearanceChoice.Light, AppearanceChoice.System];
}
