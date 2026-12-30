using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 年度账单窗口的内容（Mac <c>RecapStudio</c>）：左边选，右边是导出的那张图（和复制 / 保存的是同一份 PNG）。
/// 选项存进设置（风格、前几名、打码、勾选的项目、只算哪段），键名和 Mac 的 AppStorage 相同；
/// 年份 / 自选日期只在窗口开着时有效（Mac 同样是 <c>@State</c>），自选的起止记在 <see cref="SettingsKeys.LastCustomRange"/>。
///
/// 打码（<c>recap.mask</c>）只作用于图片：项目勾选列表是给本人选的，仍显示真名，但不设提示文字（tooltip），
/// 窗口标题和保存的文件名都不含项目名。
/// </summary>
public sealed class RecapStudioView : Grid
{
    /// <summary>Mac <c>RecapStudio.size</c>。</summary>
    public static readonly Size ViewSize = new(860, 720);

    private const double ControlsWidth = 330;

    private readonly AppServices _services;
    private readonly Grid _controls = new();
    private readonly Border _preview = new();

    private int _request;
    private string? _key;
    private bool _ready;
    private bool _copied;
    private RecapImage? _image;
    private RecapOptions? _options;
    private IReadOnlyList<RecapCandidate> _candidates = [];
    private long _unassigned;
    private int? _year;
    private CustomRange? _custom;
    private Bitmap? _previewBitmap;
    // 控件（年份/自选下拉、日期框、项目列表）只在「结构」变了才重建；只变 token 数或图时原地更新，
    // 避免后台刷新关掉打开着的下拉和日期框、或把项目列表滚回顶部。
    private string? _controlKey;
    private ScrollViewer? _listScroll;
    private readonly Dictionary<string, TextBlock> _tokenBlocks = new();
    private string? _saveError;

    /// <summary>导出用的 PNG 和 BGRA 像素；没有可用的图时为 null。</summary>
    public sealed record RecapImage(byte[] Png, byte[] Bgra, int Width, int Height);

    private sealed record Computed(UsageRecap? Recap, IReadOnlyList<RecapCandidate> Candidates, long Unassigned);

    public RecapStudioView(AppServices services)
    {
        _services = services;
        Width = ViewSize.Width;
        Height = ViewSize.Height;
        // 自己铺底色：深色主题的文字是浅色的，离屏出图时没有窗口底色可借。
        Background = Palette.PanelBackground;
        ColumnDefinitions = new ColumnDefinitions($"{ControlsWidth},1,*");
        Children.Add(_controls);
        Grid.SetColumn(_controls, 0);
        var divider = new Border { Background = Palette.Separator };
        Children.Add(divider);
        Grid.SetColumn(divider, 1);
        Children.Add(_preview);
        Grid.SetColumn(_preview, 2);

        // 报告刷新、设置变了都会走 Changed；可能来自后台线程，统一切回界面线程再算。
        _services.Changed += () => Dispatcher.UIThread.Post(Refresh);
        Dispatcher.UIThread.Post(Refresh);
    }

    /// <summary>窗口是单例，深浅色切换要跟着换底色、重建颜色已经烤进控件的部分（只在挂在树上时订阅）。</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Background = Palette.PanelBackground;
        Appearance.Changed += OnAppearanceChanged;
        if (e.Root is Window window) window.PropertyChanged += OnWindowPropertyChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Appearance.Changed -= OnAppearanceChanged;
        if (e.Root is Window window) window.PropertyChanged -= OnWindowPropertyChanged;
    }

    /// <summary>
    /// 窗口关掉只是隐藏：收起期间不跟着每次后台刷新重算、重画整张图（在界面线程上），重新打开时再补。
    /// </summary>
    private bool IsPutAway => TopLevel.GetTopLevel(this) is Window { IsVisible: false };

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && e.GetNewValue<bool>()) Refresh(reopened: true);
    }

    private void OnAppearanceChanged() => Dispatcher.UIThread.Post(() =>
    {
        Background = Palette.PanelBackground;
        Apply();
    });

    /// <summary>图已经算好（或确定没有可画的图）。测试 / 截图用。</summary>
    public bool IsReady => _ready;

    /// <summary>当前算出的图（测试用）。</summary>
    public RecapImage? CurrentImage => _image;

    /// <summary>当前的选项（测试用）。</summary>
    public RecapOptions? CurrentOptions => _options;

    // MARK: - 设置

    private RecapStyle Style => RecapStyles.Parse(_services.Settings.Str(SettingsKeys.RecapStyle, SettingsDefaults.RecapStyle))
                                ?? RecapStyle.Dark;

    private int TopCount => RecapOptions.ClampTopCount(_services.Settings.Int(SettingsKeys.RecapTopCount, SettingsDefaults.RecapTopCount));

    private bool MaskNames => _services.Settings.Bool(SettingsKeys.RecapMaskNames, SettingsDefaults.RecapMaskNames);

    private bool ExcludeUnassigned => _services.Settings.Bool(SettingsKeys.RecapExcludeUnassigned, SettingsDefaults.RecapExcludeUnassigned);

    private RecapSelection Selection => new(
        ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.RecapExcluded, SettingsDefaults.RecapExcluded)),
        ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.RecapIncludedHidden, SettingsDefaults.RecapIncludedHidden)));

    private IReadOnlySet<string> Hidden => ProjectPrefs.Parse(_services.Settings.Str(SettingsKeys.HiddenProjects, ""));

    private RecapOptions OptionsFor(UsageReport report)
    {
        var excluded = Selection.EffectiveExcluded(Hidden);
        if (_custom is { } custom)
        {
            return RecapOptions.ForRange(custom, excluded, !ExcludeUnassigned, TopCount, MaskNames);
        }
        return RecapOptions.ForYear(_year ?? UsageRecap.DefaultYear(report), excluded, !ExcludeUnassigned, TopCount, MaskNames);
    }

    private void SetIncluded(string id, bool included)
    {
        var selection = Selection;
        selection.Set(id, included, Hidden);
        _services.Settings.Set(SettingsKeys.RecapExcluded, ProjectPrefs.Serialize(selection.Excluded));
        _services.Settings.Set(SettingsKeys.RecapIncludedHidden, ProjectPrefs.Serialize(selection.IncludedHidden));
        Later(Refresh);
    }

    /// <summary>用户操作先写设置，再到下一轮派发刷新：控件在自己的事件里被换掉不安全。</summary>
    private static void Later(Action action) => Dispatcher.UIThread.Post(action, DispatcherPriority.Background);

    // MARK: - 计算与刷新

    /// <summary>选项、风格、语言或报告变了才重算（和 Mac 的 <c>.task(id: request)</c> 一样）。</summary>
    private void Refresh() => Refresh(reopened: false);

    private void Refresh(bool reopened)
    {
        if (IsPutAway) return;
        if (_services.Report is not { } report)
        {
            _ready = true;
            _image = null;
            _options = null;
            _key = null;
            Apply();
            return;
        }

        var options = OptionsFor(report);
        var style = Style;
        var key = Key(report, options, style);
        if (key == _key) return;
        // 收起期间改了选项（比如刚隐藏了一个项目）：新图算好之前，旧图不能再露出来，也不能被复制走。
        var choices = key[key.IndexOf('|')..];
        if (reopened && _key?.EndsWith(choices, StringComparison.Ordinal) != true)
        {
            _image = null;
            _ready = false;
            _controlKey = null;
            Apply();
        }
        _key = key;
        var request = ++_request;
        _ = ComputeAsync(request, report, options, style);
    }

    private async System.Threading.Tasks.Task ComputeAsync(int request, UsageReport report, RecapOptions options, RecapStyle style)
    {
        var computed = await System.Threading.Tasks.Task.Run(() => new Computed(
            UsageRecap.Build(report, options),
            UsageRecap.Candidates(report, options.Range),
            UsageRecap.UnassignedTokens(report, options.Range)));
        if (request != _request) return;

        // 渲染会泵 Dispatcher（RunJobs），期间可能又来了更新的请求：先渲到局部变量，确认仍是最新的才写回。
        var image = computed.Recap is null ? null : ToImage(ShareImageRunner.RenderRecap(computed.Recap, style));
        if (request != _request) return;

        var controlKey = ControlKey(options, style, computed, image is not null);
        var rebuild = controlKey != _controlKey || _copied;
        _controlKey = controlKey;
        _image = image;
        _candidates = computed.Candidates;
        _unassigned = computed.Unassigned;
        _options = options;
        _copied = false;
        _ready = true;
        if (rebuild)
        {
            Apply();
        }
        else
        {
            UpdateTokenLabels();
            ApplyPreview();
        }
    }

    /// <summary>控件的结构：只有这些变了才需要重建控件；token 数不算（原地更新）。</summary>
    private string ControlKey(RecapOptions options, RecapStyle style, Computed computed, bool hasImage) =>
        string.Join("|",
            style,
            options.Year?.ToString(CultureInfo.InvariantCulture) ?? "-",
            options.Range.Raw,
            options.TopCount,
            options.MaskNames,
            options.IncludeUnassigned,
            string.Join(",", options.Excluded.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)),
            string.Join(",", computed.Candidates.Select(c => c.Id + "\u001f" + c.Name)),
            computed.Unassigned > 0,
            string.Join(",", UsageRecap.Years(_services.Report!)),
            hasImage,
            L10n.CurrentLanguage);

    private void UpdateTokenLabels()
    {
        foreach (var candidate in _candidates)
        {
            if (_tokenBlocks.TryGetValue(candidate.Id, out var block)) block.Text = Fmt.Tokens(candidate.Tokens);
        }
        if (_tokenBlocks.TryGetValue(UnassignedKey, out var unassigned)) unassigned.Text = Fmt.Tokens(_unassigned);
    }

    private const string UnassignedKey = "\u0000unassigned";

    private static RecapImage? ToImage(ShareRender? render) =>
        render is null ? null : new RecapImage(render.Png, render.Bgra, render.Width, render.Height);

    private string Key(UsageReport report, RecapOptions options, RecapStyle style) =>
        string.Join("|",
            report.GeneratedAt,
            options.Range.Raw,
            options.Year?.ToString(CultureInfo.InvariantCulture) ?? "-",
            string.Join(",", options.Excluded.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)),
            options.IncludeUnassigned,
            options.TopCount,
            options.MaskNames,
            style,
            L10n.CurrentLanguage);

    // MARK: - 界面

    private void Apply()
    {
        var offset = _listScroll?.Offset ?? default;
        var focus = KeyboardFocus.Capture(_controls);
        _tokenBlocks.Clear();
        _controls.Children.Clear();
        _controls.Children.Add(BuildControls());
        // 项目列表在滚动容器里，布局之后才找得到；排在下面恢复滚动位置之前。
        if (focus is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                UpdateLayout();
                focus.Restore(_controls);
            }, DispatcherPriority.Loaded);
        }
        // 重建后把项目列表的滚动位置放回去（布局还没完成时直接设会被夹到 0，所以再排一次）。
        if (_listScroll is { } list && offset != default)
        {
            list.Offset = offset;
            Dispatcher.UIThread.Post(() => list.Offset = offset, DispatcherPriority.Background);
        }
        ApplyPreview();
    }

    private void ApplyPreview()
    {
        // 预览的位图是按 PNG 解出来的，换图时把旧的释放掉。
        _previewBitmap?.Dispose();
        _previewBitmap = null;
        _preview.Child = BuildPreview();
        _preview.Background = Palette.Tint(0.04);
    }

    private Grid BuildControls()
    {
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(18),
        };

        var top = Ui.V(12);
        top.Children.Add(Section(L10n.Tr("recap.style"), new SegmentedControl(
            RecapStyles.All.Select(s => s.Label()).ToList(),
            RecapStyles.All.ToList().IndexOf(Style),
            index =>
            {
                _services.Settings.Set(SettingsKeys.RecapStyle, RecapStyles.All[index].RawValue());
                Later(Refresh);
            }, onCanvas: true)));
        top.Children.Add(PeriodSection());
        Grid.SetRow(top, 0);
        root.Children.Add(top);

        var projects = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(0, 12, 0, 12) };
        var head = Ui.V(6);
        head.Children.Add(Ui.Text(L10n.Tr("recap.projects"), 12, FontWeight.SemiBold, Palette.Foreground, maxLines: 1));
        head.Children.Add(Ui.Text(L10n.Tr("recap.projects_help"), 11, null, Palette.Secondary, wrap: true));
        projects.Children.Add(head);
        var list = ProjectList();
        Grid.SetRow(list, 1);
        projects.Children.Add(list);
        Grid.SetRow(projects, 1);
        root.Children.Add(projects);

        var bottom = Ui.V(12);
        bottom.Children.Add(StepperRow());
        bottom.Children.Add(MaskRow());
        bottom.Children.Add(ButtonRow());
        if (_saveError is { } error)
        {
            bottom.Children.Add(Ui.Text(error, 11, null, Palette.Bad, wrap: true, selectable: true));
        }
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);
        return root;
    }

    private Control PeriodSection()
    {
        IReadOnlyList<int> years = _services.Report is { } report ? UsageRecap.Years(report) : Array.Empty<int>();
        var options = years.Select(y => y.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        options.Add(L10n.Tr("timerange.custom"));
        var selected = _custom is not null
            ? options.Count - 1
            : Math.Max(0, years.ToList().IndexOf(_year ?? (_services.Report is { } r ? UsageRecap.DefaultYear(r) : -1)));
        var box = Ui.V(6);
        box.Children.Add(Ui.Text(L10n.Tr("recap.period"), 12, FontWeight.SemiBold, Palette.Foreground, maxLines: 1));
        box.Children.Add(Picker.Make(options, selected, index =>
        {
            if (index >= years.Count)
            {
                var last = CustomRange.Parse(_services.Settings.Str(SettingsKeys.LastCustomRange, SettingsDefaults.LastCustomRange));
                _custom = last ?? (_services.Report is { } report ? CustomRange.RecentMonth(report) : null);
                _year = null;
            }
            else
            {
                _year = years[index];
                _custom = null;
            }
            Later(Refresh);
        }).Named(L10n.Tr("recap.period")));
        if (_custom is { } custom)
        {
            box.Children.Add(new CustomRangeFields(custom, next =>
            {
                _custom = next;
                _services.Settings.Set(SettingsKeys.LastCustomRange, next.Raw);
                Later(Refresh);
            }));
        }
        return box;
    }

    private Control ProjectList()
    {
        var rows = Ui.V(0);
        var options = _options;
        // 刷新只改 token 数时列表不重建，滚回来的行要读新的数，所以按序号现取。
        Control Row(int i)
        {
            var candidate = _candidates[i];
            var on = options is null || !options.Excluded.Contains(candidate.Id);
            return ProjectRow(candidate.Name, candidate.Tokens, on,
                included => SetIncluded(candidate.Id, included), candidate.Id);
        }
        if (_candidates.Count > LongList.Threshold)
        {
            rows.Children.Add(LongList.Make(_candidates.Count, Row));
        }
        else
        {
            for (var i = 0; i < _candidates.Count; i++) rows.Children.Add(Row(i));
        }
        if (_unassigned > 0)
        {
            var on = !ExcludeUnassigned;
            rows.Children.Add(ProjectRow(L10n.Tr("recap.unassigned"), _unassigned, on, included =>
            {
                _services.Settings.Set(SettingsKeys.RecapExcludeUnassigned, !included);
                Later(Refresh);
            }, UnassignedKey));
        }
        _listScroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        return new Border
        {
            Background = Palette.GroupFill,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(0, 4),
            ClipToBounds = true,
            Child = _listScroll,
        };
    }

    /// <summary>一行：勾选框、名字（中间省略）、token 数。没有 tooltip，避免打码时把真名挂出来。</summary>
    private Control ProjectRow(string name, long tokens, bool on, Action<bool> onChange, string key)
    {
        var content = new Grid { ColumnSpacing = 8, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        // Mac: .lineLimit(1).truncationMode(.middle)
        content.Children.Add(new MiddleTruncatedText(name, 12, Palette.Foreground, Type.Font));
        var count = Ui.Text(Fmt.Tokens(tokens), 12, null, Palette.Secondary, mono: true, maxLines: 1);
        _tokenBlocks[key] = count;
        Grid.SetColumn(count, 1);
        content.Children.Add(count);
        var box = new CheckBox { IsChecked = on, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.Named(name, Fmt.Tokens(tokens));
        box.Padding = new Thickness(6, 2, 10, 2);
        box.IsCheckedChanged += (_, _) => onChange(box.IsChecked == true);
        return new Border { Padding = new Thickness(0, 2, 6, 2), Child = box };
    }

    private Control StepperRow()
    {
        var count = TopCount;
        var row = Ui.H(8);
        row.Children.Add(Ui.Text(L10n.Tr("recap.top_count", count), 12, null, Palette.Foreground, maxLines: 1));
        row.Children.Add(StepButton("−", -1, count > RecapOptions.MinTopCount));
        row.Children.Add(StepButton("+", 1, count < RecapOptions.MaxTopCount));
        return row;
    }

    private Control StepButton(string sign, int delta, bool enabled)
    {
        var button = Ui.StandardButton(sign, () => Step(delta), enabled: enabled);
        button.Tag = new Ui.FieldTag($"recap:top:{delta}", "");
        // 「−」读不出来：读按下后会显示前几个。
        return button.Named(L10n.Tr("recap.top_count", RecapOptions.ClampTopCount(TopCount + delta)));
    }

    private void Step(int delta)
    {
        _services.Settings.Set(SettingsKeys.RecapTopCount,
            RecapOptions.ClampTopCount(TopCount + delta));
        Later(Refresh);
    }

    private Control MaskRow()
    {
        var row = Ui.H(8);
        row.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(Toggle.Make(MaskNames, on =>
        {
            _services.Settings.Set(SettingsKeys.RecapMaskNames, on);
            Later(Refresh);
        }).Named(L10n.Tr("recap.mask")));
        row.Children.Add(Ui.Text(L10n.Tr("recap.mask"), 12, null, Palette.Foreground, maxLines: 1));
        return row;
    }

    private Control ButtonRow()
    {
        var row = Ui.H(8);
        var image = _image is not null;
        row.Children.Add(Ui.ProminentButton(_copied ? L10n.Tr("recap.copied") : L10n.Tr("recap.copy"), Copy, enabled: image));
        row.Children.Add(Ui.StandardButton(L10n.Tr("recap.save"), () => _ = SaveAsync(), enabled: image));
        return row;
    }

    private static Control Section(string title, Control content)
    {
        var box = Ui.V(6);
        box.Children.Add(Ui.Text(title, 12, FontWeight.SemiBold, Palette.Foreground, maxLines: 1));
        box.Children.Add(content);
        return box;
    }

    private Control BuildPreview()
    {
        if (_image is { } image)
        {
            _previewBitmap = new Bitmap(new MemoryStream(image.Png));
            var picture = new Image
            {
                Source = _previewBitmap,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
            };
            return new ScrollViewer
            {
                Content = new Border
                {
                    Margin = new Thickness(22),
                    CornerRadius = new CornerRadius(10),
                    ClipToBounds = true,
                    BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 2, Blur = 8, Color = Color.FromArgb(64, 0, 0, 0) }),
                    Child = picture,
                },
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };
        }
        if (_ready)
        {
            return new TextBlock
            {
                Text = L10n.Tr("recap.empty"),
                Foreground = Palette.Secondary,
                Margin = new Thickness(0, 260, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
        }
        return new Panel();
    }

    private void Copy()
    {
        if (_image is not { } image) return;
        var owner = TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (!ShareClipboard.TrySetPng(image.Png, image.Width, image.Height, image.Bgra, owner)) return;
        _copied = true;
        Later(Apply);
    }

    private async System.Threading.Tasks.Task SaveAsync()
    {
        if (_image is not { } image || _options is not { } options) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L10n.Tr("recap.save"),
                SuggestedFileName = FileName(options),
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
            });
            if (file is null) return;
            WriteAtomically(file.Path.LocalPath, image.Png);
            _saveError = null;
        }
        catch (Exception e)
        {
            // Mac 这里是 NSAlert(error:)。Windows 上没有统一的弹窗，就在预览旁边的控件里显示错误（系统原文）。
            Trace.WriteLine($"kanjo: recap save failed: {e.Message}");
            _saveError = e.Message;
        }
        Later(Apply);
    }

    /// <summary>先写同目录的临时文件，再替换目标：失败不会留下半截 PNG。</summary>
    public static void WriteAtomically(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Mac 的文件名：<c>kanjo-2026.png</c> 或 <c>kanjo-2026-03-01-2026-03-31.png</c>。不含项目名。</summary>
    public static string FileName(RecapOptions options) =>
        "kanjo-" + (options.Year is { } year ? year.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                              : $"{options.Range.First}-{options.Range.Last}") + ".png";
}

/// <summary>
/// 年度账单窗口（Mac <c>RecapWindowController</c>）：只开一个，关掉只是隐藏，下次打开还是原来的选择。
/// 标题是固定的「Usage recap」，不带项目名。
/// </summary>
public sealed class RecapWindow : Window
{
    private static RecapWindow? _shared;

    private readonly RecapStudioView _view;
    private bool _placed;

    /// <summary>平时用 <see cref="Show(AppServices)"/>；直接建只给测试用。</summary>
    public RecapWindow(AppServices services)
    {
        Title = L10n.Tr("recap.window_title");
        Width = RecapStudioView.ViewSize.Width;
        Height = RecapStudioView.ViewSize.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _view = new RecapStudioView(services);
        Closing += (_, e) =>
        {
            if (e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            Hide();
        };
    }

    /// <summary>第一次居中（Mac 的 <c>center()</c>），以后留在原处，只在那里放不下时挪一挪。</summary>
    private void Place()
    {
        var screen = (PanelWindow.TryGetCursorPosition() is { } cursor ? Screens.ScreenFromPoint(cursor) : null)
                     ?? Screens.Primary;
        if (screen is null) return;
        Place(Screens.All.Select(Area).ToList(), Area(screen));
    }

    private static ScreenArea Area(Avalonia.Platform.Screen screen)
    {
        var work = screen.WorkingArea;
        return new ScreenArea(new ScreenRect(work.X, work.Y, work.Width, work.Height), screen.Scaling);
    }

    /// <summary>放到这些屏幕里的一块上；第一次（或原来的屏幕没了）用 <paramref name="preferred"/>。</summary>
    public void Place(IReadOnlyList<ScreenArea> screens, ScreenArea preferred)
    {
        var size = RecapStudioView.ViewSize;
        ScreenRect? current = _placed
            ? new ScreenRect(Position.X, Position.Y,
                (int)(Width * DesktopScaling), (int)((Height + WindowFit.TitleBarDip) * DesktopScaling))
            : null;
        var fit = WindowFit.Place(screens, preferred, size.Width, size.Height, current);
        Width = _view.Width = fit.Width;
        Height = _view.Height = fit.Height;
        Position = new PixelPoint(fit.X, fit.Y);
        _placed = true;
    }

    /// <summary>打开（或把已经开着的窗口提到前面）。</summary>
    public static void Show(AppServices services)
    {
        _shared ??= new RecapWindow(services);
        _shared.Title = L10n.Tr("recap.window_title");
        // 最小化着也算开着：先还原，不然点了按钮什么也不出现。
        if (_shared.WindowState == WindowState.Minimized) _shared.WindowState = WindowState.Normal;
        _shared.Place();
        if (!_shared.IsVisible) _shared.Show();
        _shared.Activate();
    }
}
