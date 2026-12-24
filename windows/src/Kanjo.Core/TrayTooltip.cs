namespace Kanjo.Core;

/// <summary>托盘状态：正常 / 出错 / 正在加载。</summary>
public enum TrayStatus
{
    Normal,
    Error,
    Loading,
}

/// <summary>
/// 托盘 tooltip 与图标状态。Windows 托盘图标不能显示文字，所以 Mac 菜单栏上的金额改成 tooltip：
/// `Kanjo · $3,057`（打开「显示时间范围」后是 `Kanjo · $3,057 · 30d`）。Mac 菜单栏用 T 图标区分
/// token 模式；tooltip 里只能靠文字，所以带单位：`Kanjo · 23.5B tok`。
/// </summary>
public static class TrayTooltip
{
    public const string AppName = "Kanjo";

    /// <summary>工具提示里的那一段文字；不想显示金额时返回 null（只剩图标）。</summary>
    public static string? AmountText(
        bool hasReport,
        bool hasError,
        bool showAmount,
        MenuBarMode mode,
        double cost,
        long tokens,
        string currency,
        TimeRange range,
        bool showRange = false)
    {
        if (!hasReport && hasError)
        {
            return showAmount ? (mode == MenuBarMode.Tokens ? "— tok" : "$—") : null;
        }
        if (!showAmount || !hasReport) return null;
        return MenuBarText.Make(mode, cost, tokens, currency, range, includeUnit: true, showRange: showRange);
    }

    /// <summary>完整 tooltip：`Kanjo`、`Kanjo · $3,057` 或 `Kanjo · $3,057 · 30d`。</summary>
    public static string Build(
        bool hasReport,
        bool hasError,
        bool showAmount,
        MenuBarMode mode,
        double cost,
        long tokens,
        string currency,
        TimeRange range,
        bool showRange = false)
    {
        var text = AmountText(hasReport, hasError, showAmount, mode, cost, tokens, currency, range, showRange);
        return string.IsNullOrEmpty(text) ? AppName : $"{AppName} · {text}";
    }

    /// <summary>手上有报告就是正常图标（刷新失败只在面板里提示），没报告才区分出错 / 加载中（和 Mac 菜单栏一致）。</summary>
    public static TrayStatus Status(bool hasReport, bool hasError) =>
        hasReport ? TrayStatus.Normal : hasError ? TrayStatus.Error : TrayStatus.Loading;
}
