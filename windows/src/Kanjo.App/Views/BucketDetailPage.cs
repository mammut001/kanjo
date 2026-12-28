using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 桶详情（ProjectDetailView.swift 里的 BucketDetailView）：Unattributed / Excluded。
/// 桶没有 by_day，范围下按会话 started 过滤，金额是这些会话之和。
/// </summary>
public sealed class BucketDetailPage : ScrollPage, IRefreshablePage
{
    private readonly AppServices _services;
    private readonly string _kind;
    private readonly Action _onBack;
    private readonly bool _snapshot;
    private readonly SessionListState _sessionListState = new();

    public BucketDetailPage(AppServices services, string kind, UsageReport report, Action onBack,
        bool snapshot = false) : base(snapshot)
    {
        _services = services;
        _kind = kind;
        _onBack = onBack;
        _snapshot = snapshot;
        Content = Build(report);
    }

    bool IRefreshablePage.TryRefresh()
    {
        if (_services.Report is not { } report) return false;
        var keepOffset = !_snapshot ? TargetOffset : 0;
        Content = Build(report);
        if (keepOffset > 0) RestoreOffsetLater(keepOffset);
        return true;
    }

    private Control Build(UsageReport report)
    {
        var services = _services;
        var kind = _kind;
        var ctx = new RangeContext(report, services.Settings.GetString(SettingsKeys.TimeRange), services.Now);
        var raw = kind == "excluded" ? report.Buckets.Excluded : report.Buckets.Unattributed;
        var bucket = RangeEngine.Filter(raw, ctx.Spec);
        var currency = report.Currency;

        var header = Ui.V(3);
        header.Children.Add(Ui.Text(
            kind == "excluded" ? L10n.Tr("overview.excluded") : L10n.Tr("overview.unattributed"),
            15, FontWeight.SemiBold, family: Type.Display));

        var amountRow = Ui.H(4);
        amountRow.Children.Add(Widgets.HeroAmount(Fmt.Money(bucket.Cost, currency), 30));
        if (report.CostNoteDisplayText is { } note)
        {
            var info = Icons.InfoCircle(10, Palette.Secondary);
            info.Margin = new Thickness(0, 4, 0, 0);
            amountRow.Children.Add(info);
            // cost_note 挂在金额 + ⓘ 整行上（Mac 同样）。
            amountRow.Background = Brushes.Transparent;
            amountRow.HorizontalAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(amountRow, note);
        }
        header.Children.Add(amountRow);

        if (bucket.Credits > 0)
        {
            var credits = Ui.Text(L10n.Tr("overview.credits_count", Fmt.Credits(bucket.Credits)),
                11, null, Palette.Secondary, maxLines: 1);
            ToolTip.SetTip(credits, L10n.Tr("common.credits_help"));
            header.Children.Add(credits);
        }

        var usageText = bucket.FirstActive is null
            ? L10n.Tr("project.no_usage")
            : ShortDate.Range(bucket.FirstActive, bucket.LastActive);
        header.Children.Add(Ui.Text(ProjectSubtitleText.Make(ctx.Range, bucket.Sessions, usageText), 11, null,
            Palette.Secondary, wrap: true));

        if (ctx.Caption is { } caption)
        {
            var combined = caption + L10n.Tr("project.bucket.by_session_start");
            var line = new RangeCaptionLine(new RangeCaptionResult(combined, ctx.CaptionHelp));
            line.Margin = new Thickness(0, 1, 0, 0);
            header.Children.Add(line);
        }

        var explanation = Ui.Text(
            SessionAttributionInfo.Explanation(kind == "excluded" ? "excluded" : "none",
                report.Config.DominantThreshold), 10.5, null, Palette.Secondary, wrap: true);
        explanation.Margin = new Thickness(0, 8, 0, 0);
        header.Children.Add(explanation);
        // Mac：头部不套卡片，只缩进 rowInset。
        header.Margin = new Thickness(Metrics.RowInset, 0, Metrics.RowInset, 0);

        var sessions = Chrome.Section(L10n.TrL(null, "project.section.sessions",
                bucket.SessionsDetail.Count),
            new SessionList(services, bucket.SessionsDetail, report.Config.DominantThreshold, currency,
                state: _sessionListState));

        return DetailPage.Build(L10n.Tr("disk.navigation.overview"), _onBack, [header, sessions]);
    }
}

/// <summary>
/// 加载页（InitialLoadingView）：居中的转圈 + 「Loading…」，超过 3 秒再补一句首次扫描说明和已用秒数。
/// <c>startedAt</c> 给了就按「加载开始时间」每秒走一次（没有开始时间时从本页出现算起）；
/// 否则按固定的 <c>simulatedSeconds</c> 画一帧（<c>--route loading:N</c> / 截图）。
/// </summary>
public sealed class LoadingPage : Grid
{
    private readonly Func<DateTimeOffset?>? _startedAt;
    private readonly DateTimeOffset _createdAt = DateTimeOffset.UtcNow;
    private readonly StackPanel _hint = new() { Orientation = Orientation.Vertical, Spacing = 6 };
    private readonly TextBlock _seconds;
    private Avalonia.Threading.DispatcherTimer? _timer;

    public LoadingPage(double simulatedSeconds = 0, Func<DateTimeOffset?>? startedAt = null)
    {
        _startedAt = startedAt;
        // 内容区至少铺满面板高度减底栏，转圈垂直居中（和 Mac 的 Spacer 一样）。
        MinHeight = Metrics.PanelHeight - 110;
        HorizontalAlignment = HorizontalAlignment.Stretch;

        var box = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var spinner = new Spinner(16, Palette.Secondary)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        box.Children.Add(spinner);
        var loading = Ui.Text(L10n.Tr("common.loading"), 11, FontWeight.Medium, Palette.Secondary);
        loading.TextAlignment = TextAlignment.Center;
        box.Children.Add(loading);

        var explanation = Ui.Text(FirstScanHint.Explanation(), 11, null, Palette.Secondary, wrap: true);
        explanation.TextAlignment = TextAlignment.Center;
        _hint.Children.Add(explanation);
        _seconds = Ui.Text("", 10.5, null, Palette.Secondary);
        _seconds.TextAlignment = TextAlignment.Center;
        _hint.Children.Add(_seconds);
        _hint.Margin = new Thickness(28, 0, 28, 0);
        box.Children.Add(_hint);
        Children.Add(box);

        if (startedAt is null)
        {
            Show(TimeSpan.FromSeconds(Math.Max(0, simulatedSeconds)));
            return;
        }
        Tick();
        AttachedToVisualTree += (_, _) =>
        {
            _timer?.Stop();
            _timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _timer?.Stop();
            _timer = null;
        };
    }

    private void Tick()
    {
        var elapsed = DateTimeOffset.UtcNow - (_startedAt?.Invoke() ?? _createdAt);
        Show(elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero);
    }

    private void Show(TimeSpan elapsed)
    {
        _hint.IsVisible = FirstScanHint.ShouldShow(false, elapsed);
        _seconds.Text = FirstScanHint.ElapsedText(elapsed);
    }
}

/// <summary>
/// 项目行右键菜单 / 悬停按钮用到的动作（ProjectActions.swift）。Windows 上：
/// 终端用 Windows Terminal（`wt -d`），没有就用 PowerShell；Finder 换成资源管理器。
/// </summary>
public static class ProjectActions
{
    /// <summary>Optional launch override for isolated hosts.</summary>
    public static Action<string, IReadOnlyList<string>>? LaunchOverride { get; set; }

    /// <summary>
    /// 一次启动请求（程序、参数、工作目录；<c>OwnWindow</c> = 控制台程序要开自己的可见窗口；
    /// <c>Verbatim</c> = 参数原样拼成命令行，引号已经写好）。
    /// </summary>
    public sealed record LaunchRequest(string File, IReadOnlyList<string> Arguments, string? WorkingDirectory,
        bool OwnWindow = false, bool Verbatim = false);

    /// <summary>带工作目录的启动覆盖（测试 / 隔离宿主）；优先于 <see cref="LaunchOverride"/>。</summary>
    public static Action<LaunchRequest>? LaunchRequestOverride { get; set; }
    /// <summary>第一个仍然存在的路径（主路径优先）。</summary>
    public static string? ExistingPath(Project project) =>
        PathKinds.SplitPaths(project.Paths.ToList()).Primary
            .Concat(PathKinds.SplitPaths(project.Paths.ToList()).Temporary)
            .FirstOrDefault(Directory.Exists);

    /// <summary>复制用的路径：存在的优先，否则第一个主路径。</summary>
    public static string? DisplayPath(Project project)
    {
        if (ExistingPath(project) is { } existing) return existing;
        var split = PathKinds.SplitPaths(project.Paths.ToList());
        return split.Primary.FirstOrDefault() ?? project.Paths.FirstOrDefault();
    }

    /// <summary>打开终端：优先 Windows Terminal，否则 PowerShell。</summary>
    public static void OpenInTerminal(string path)
    {
        var command = TerminalCommand(path, OperatingSystem.IsWindows() && WhichOnPath("wt.exe") is not null);
        Launch(command);
    }

    /// <summary>
    /// 路径只当工作目录传：拼进 PowerShell 脚本会被弯引号（’ 等）提前闭合，
    /// 放进 wt 的参数里每个 ';' 又会被拆成新的 wt 子命令。
    /// </summary>
    public static LaunchRequest TerminalCommand(string path, bool hasWindowsTerminal) =>
        hasWindowsTerminal
            ? new LaunchRequest("wt.exe", ["-d", "."], path)
            : new LaunchRequest("powershell.exe", ["-NoExit"], path, OwnWindow: true);

    /// <summary>
    /// 资源管理器按逗号拆自己的参数，路径必须带引号，否则 <c>C:\a,b</c> 会打开「此电脑」。
    /// .NET 只在有空格时才加引号，所以这里自己写好整个参数。
    /// </summary>
    public static LaunchRequest ExplorerCommand(string path) =>
        new("explorer.exe", [$"/select,\"{path}\""], null, Verbatim: true);

    /// <summary>在资源管理器里选中该项目路径。</summary>
    public static void ShowInExplorer(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Launch(ExplorerCommand(path));
            return;
        }
        // 开发运行为 macOS：用 open -R 近似（仅用于对图 / 自测）。
        if (OperatingSystem.IsMacOS()) Launch(new LaunchRequest("open", ["-R", path], null));
    }

    /// <summary>打开网址（billing 页面 / 部署指南）。</summary>
    public static void OpenUrl(string url)
    {
        if (LaunchOverride is { } launch) { launch(url, []); return; }
        try
        {
            var psi = new ProcessStartInfo(url) { UseShellExecute = true };
            using var _ = Process.Start(psi);
        }
        catch (Exception)
        {
            // 打不开就忽略。
        }
    }

    /// <summary>复制到剪贴板。由面板在构建时注入实现（headless 下没有剪贴板，忽略失败）。</summary>
    public static Action<string>? ClipboardWriter { get; set; }

    public static void Copy(string text)
    {
        try
        {
            ClipboardWriter?.Invoke(text);
        }
        catch (Exception)
        {
            // 没有剪贴板（headless）时忽略。
        }
    }

    private static void Launch(LaunchRequest command)
    {
        if (LaunchRequestOverride is { } request)
        {
            request(command);
            return;
        }
        if (LaunchOverride is { } launch) { launch(command.File, command.Arguments); return; }
        try
        {
            using var _ = Process.Start(StartInfo(command));
        }
        catch (Exception)
        {
            // 目标程序不存在时静默失败（和 Mac 的 best-effort 一致）。
        }
    }

    /// <summary>
    /// 控制台程序（PowerShell）要自己的可见窗口：本程序没有控制台，<c>CreateNoWindow</c> 起的进程
    /// 用户根本看不到，所以走 ShellExecute。ShellExecute 会先在工作目录里找不带路径的文件名，
    /// 项目目录里不可信，这里换成系统目录下的全路径。
    /// </summary>
    public static ProcessStartInfo StartInfo(LaunchRequest request)
    {
        var file = request.File;
        if (request.OwnWindow && file == "powershell.exe" && OperatingSystem.IsWindows())
        {
            file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
        }
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = request.OwnWindow,
            CreateNoWindow = !request.OwnWindow,
        };
        if (request.WorkingDirectory is not null) psi.WorkingDirectory = request.WorkingDirectory;
        if (request.Verbatim) psi.Arguments = string.Join(' ', request.Arguments);
        else foreach (var arg in request.Arguments) psi.ArgumentList.Add(arg);
        return psi;
    }

    private static string? WhichOnPath(string name) => CliRunner.WhichOnPath(name);
}
