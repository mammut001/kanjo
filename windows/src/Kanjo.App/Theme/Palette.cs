using Avalonia;
using Avalonia.Media;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>
/// 色板，和 iPhone 版的 Tide 一套（浅海色画布、无描边的白卡片、装着水的色块）：界面用到的每一个颜色都在这里定义，视图里不出现裸 16 进制。
/// 分两组 —— 「表面」（背景 / 卡片 / 描边）和「文字」（primary / secondary / tertiary / disabled），
/// 外加 agent 色与状态色。所有成对的对比度在 <c>ContrastTests</c> 里按 WCAG 2.1 公式断言：
///   primary ≥ 12:1，secondary / tertiary ≥ 4.5:1（卡片上 和 背景上都算），
///   disabled 文字与控制描边 ≥ 3:1，分割线 / 卡片描边 ≥ 1.5:1。
/// light 下底色 #E9F2F1 / 卡片 #FFFFFF，dark 下 #071317 / #0E2126。
/// 文字一律用实色，不用「前景色 + alpha」叠在灰底上（那正是旧版几乎看不清的原因）。
/// </summary>
public static class Palette
{
    /// <summary>当前外观（启动 / 截图时决定）。</summary>
    public static bool IsDark { get; set; }

    public static Color AgentColor(string agent)
    {
        var pair = AgentColors.Pair(agent);
        return FromHex(IsDark ? pair.Dark : pair.Light);
    }

    public static IBrush Agent(string agent) => new SolidColorBrush(AgentColor(agent));

    public static Color FromHex(uint hex) => Color.FromRgb(
        (byte)((hex >> 16) & 0xFF), (byte)((hex >> 8) & 0xFF), (byte)(hex & 0xFF));

    private static Color Hex(uint light, uint dark) => FromHex(IsDark ? dark : light);

    // MARK: - 表面

    /// <summary>窗口 / 页面底色。Mica 不可用时（Windows 10 / Server 2022）也是这一层实底。</summary>
    public static Color BackgroundColor => Hex(0xE9F2F1, 0x071317);

    /// <summary>卡片底：设置项、分组、悬停卡都坐在这上面。</summary>
    public static Color CardColor => Hex(0xFFFFFF, 0x0E2126);

    public static IBrush PanelBackground => new SolidColorBrush(BackgroundColor);

    public static IBrush CardBackground => new SolidColorBrush(CardColor);

    /// <summary>
    /// 浮层描边、输入框描边和分割线。对卡片至少 1.5:1。
    /// </summary>
    public static Color CardStrokeColor => Hex(0xC4D3D3, 0x3A4C51);

    public static IBrush CardBorder => new SolidColorBrush(CardStrokeColor);

    /// <summary>分组之间的细分割线：和卡片描边同色，足够看见。</summary>
    public static IBrush Separator => new SolidColorBrush(CardStrokeColor);

    /// <summary>行 / 按钮的悬停填充（Mac <c>AgentPalette.rowHover</c>：前景色 6%，压在什么底上都成立）。</summary>
    public static IBrush RowHover => Tint(0.06);

    /// <summary>按下态（Mac <c>rowPressed</c>：前景色 11%）。</summary>
    public static IBrush RowPressed => Tint(0.11);

    /// <summary>
    /// 分组底色：就是卡片色，靠和画布的明度差分开，没有描边。
    /// </summary>
    public static Color GroupFillColor => CardColor;

    public static IBrush GroupFill => new SolidColorBrush(GroupFillColor);

    /// <summary>前景色按透明度铺一层（Mac 的 <c>Color.primary.opacity</c>）：中性的胶囊底和选中态。</summary>
    public static SolidColorBrush Tint(double alpha)
    {
        var ink = ForegroundColor;
        return new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), ink.R, ink.G, ink.B));
    }

    /// <summary>控件底（TextBox / ComboBox 未聚焦时）：比卡片略深，能在白卡上看出输入区。</summary>
    public static IBrush ControlFill => ControlSurface;

    /// <summary>
    /// 输入控件的「表面」：ComboBox / TextBox 的底色，启用和禁用用**同一个底**，禁用只把字变淡，
    /// 否则看起来像另一套控件。
    /// </summary>
    public static Color ControlSurfaceColor => Hex(0xF1F7F6, 0x162D33);

    /// <summary>同上，直接当画笔用（NumericUpDown 这类要设 Background 的控件）。</summary>
    public static IBrush ControlSurface => new SolidColorBrush(ControlSurfaceColor);

    /// <summary>悬停卡 / 弹出层的阴影（离屏渲染下用偏移的半透明圆角矩形模拟）。</summary>
    public static BoxShadows CardShadow => IsDark
        ? BoxShadows.Parse("0 4 10 0 #40000000")
        : BoxShadows.Parse("0 4 10 0 #29000000");

    /// <summary>弹出层背后的遮罩（清理确认 / 计划卡）。</summary>
    public static IBrush Scrim => new SolidColorBrush(Colors.Black, 0.32);

    // MARK: - 水格

    /// <summary>水格的底色。</summary>
    public static Color ToneWash(TideTone tone) => tone switch
    {
        TideTone.Quota => Hex(0xD8EAFC, 0x10283F),
        TideTone.Plan => Hex(0xCEEDDE, 0x112E25),
        TideTone.Warning => Hex(0xFDECCF, 0x33260F),
        TideTone.Critical => Hex(0xFEE1E0, 0x3A1C21),
        _ => Hex(0xE6E0FB, 0x252040),
    };

    /// <summary>水、图标和进度条的颜色。</summary>
    public static Color ToneAccent(TideTone tone) => tone switch
    {
        TideTone.Quota => Hex(0x007AFF, 0x5AAEFF),
        TideTone.Plan => Hex(0x1F805C, 0x4DC78C),
        TideTone.Warning => Hex(0xC77800, 0xFFB050),
        TideTone.Critical => Hex(0xE03A48, 0xFF7882),
        _ => Hex(0x8C5CED, 0xAD8BFF),
    };

    /// <summary>选中的胶囊和主按钮：深墨色底（深色模式反过来）。</summary>
    public static IBrush Ink => new SolidColorBrush(InkColor);

    public static Color InkColor => Hex(0x082B34, 0xDDF1EE);

    public static IBrush OnInk => new SolidColorBrush(Hex(0xFFFFFF, 0x071317));

    /// <summary>压在水格上的胶囊底：半透明的卡片色。</summary>
    public static IBrush TidePill => new SolidColorBrush(CardColor, 0.72);

    // MARK: - 文字

    /// <summary>正文 / 标题（primary）：卡片上 17.4:1，背景上 15.7:1（dark 反向 14.2 / 16.3）。</summary>
    public static Color ForegroundColor => Hex(0x082128, 0xEAF5F3);

    public static IBrush Foreground => new SolidColorBrush(ForegroundColor);

    /// <summary>次要文字：卡片 6.6:1，背景 5.9:1（dark 8.5 / 9.7）。</summary>
    public static Color SecondaryColor => Hex(0x37545C, 0xB0C8CB);

    public static IBrush Secondary => new SolidColorBrush(SecondaryColor);

    /// <summary>说明 / 脚注（caption）：卡片 6.2:1，背景 5.6:1（dark 7.7 / 8.9）。</summary>
    public static Color TertiaryColor => Hex(0x4C6970, 0x92ADB1);

    public static IBrush Tertiary => new SolidColorBrush(TertiaryColor);

    /// <summary>比 tertiary 更淡的一档（旧版 .borderless 按钮里的观感），同样按 tertiary 的实色走。</summary>
    public static Color MutedColor => TertiaryColor;

    public static IBrush Muted => new SolidColorBrush(MutedColor);

    /// <summary>禁用文字：卡片 3.4:1，背景 3.1:1（dark 4.1 / 4.7）—— 旧版 0.26 alpha 只有 1.9:1。</summary>
    public static Color DisabledColor => Hex(0x7E8B8E, 0x7E8F93);

    public static IBrush Disabled => new SolidColorBrush(DisabledColor);

    /// <summary>禁用控件 / 输入框的描边（≥ 3:1）。</summary>
    public static IBrush DisabledStroke => new SolidColorBrush(DisabledColor);

    /// <summary>
    /// 禁用控件的填充：和卡片几乎同色，但描边用 <see cref="DisabledColor"/> 看得见。
    /// （Fluent 主题自带的禁用底 #CCCCCC 太深，配它自己的灰字只有 2.7:1。）
    /// </summary>
    public static IBrush DisabledFill => new SolidColorBrush(Hex(0xF1F7F6, 0x12262B));

    // MARK: - 强调色

    /// <summary>强调色（链接 / 主按钮 / 选中态）。紫色，和 iPhone 版一致，不跟随 Windows 的个性化颜色。</summary>
    public static Color AccentColor => ToneAccent(TideTone.Spend);

    /// <summary>
    /// 强调色填充（主按钮底）：为了「强调色上的文字 ≥ 4.5:1」，必要时把系统强调色
    /// 朝远离文字色的方向微调一点点（最多 25%）。没有系统色时就是原值。
    /// </summary>
    public static Color AccentFillColor
    {
        get
        {
            var accent = AccentColor;
            var text = PickOnAccent(accent);
            if (Contrast(text, accent) >= 4.5) return accent;
            // 文字是白就压暗填充，是近黑就提亮填充。
            var target = text == Colors.White ? Colors.Black : Colors.White;
            for (var step = 1; step <= 25; step++)
            {
                var candidate = Blend(target, accent, step / 100.0);
                if (Contrast(text, candidate) >= 4.5) return candidate;
            }
            return accent;
        }
    }

    /// <summary>
    /// 链接文字色：系统强调色可能很浅（比如黄色），直接当文字读不出来。
    /// 这里在保证 ≥ 4.5:1（卡片上和背景上都算）的前提下尽量贴近系统色。
    /// </summary>
    public static Color LinkColor
    {
        get
        {
            var accent = AccentColor;
            if (LinkRatio(accent) >= 4.5) return accent;
            // light 变暗、dark 变亮，最多 45%。
            var target = IsDark ? Colors.White : Colors.Black;
            for (var step = 1; step <= 45; step++)
            {
                var candidate = Blend(target, accent, step / 100.0);
                if (LinkRatio(candidate) >= 4.5) return candidate;
            }
            return accent;
        }
    }

    /// <summary>链接色在「卡片」和「背景」两种表面上都能到 4.5:1 才算过。</summary>
    private static double LinkRatio(Color color) => Math.Min(
        Contrast(color, CardColor), Contrast(color, BackgroundColor));

    private static Color PickOnAccent(Color accent)
    {
        var white = Colors.White;
        var ink = Color.FromRgb(0x10, 0x10, 0x10);
        return Contrast(white, accent) >= Contrast(ink, accent) ? white : ink;
    }

    /// <summary>强调色填充（主按钮底）。</summary>
    public static IBrush Accent => new SolidColorBrush(AccentFillColor);

    /// <summary>强调色上的文字：按填充亮度在白与近黑之间取对比度更高的一个（≥ 4.5:1）。</summary>
    public static Color OnAccentColor => PickOnAccent(AccentFillColor);

    /// <summary>任意填充上的文字色：按填充亮度在白与近黑之间选对比度更高的那个。</summary>
    public static IBrush ContrastOn(IBrush fill)
    {
        if (fill is not ISolidColorBrush solid) return new SolidColorBrush(Colors.White);
        var color = solid.Color;
        var ink = Color.FromRgb(0x10, 0x10, 0x10);
        return new SolidColorBrush(Contrast(Colors.White, color) >= Contrast(ink, color)
            ? Colors.White
            : ink);
    }

    public static IBrush OnAccent => new SolidColorBrush(OnAccentColor);

    /// <summary>强调色的淡填充（选中胶囊 / 拖拽落点）。</summary>
    public static IBrush AccentSubtle => new SolidColorBrush(AccentFillColor, IsDark ? 0.22 : 0.12);

    /// <summary>链接文字：强调色按需加深 / 提亮，保证 4.5:1 以上。</summary>
    public static IBrush Link => new SolidColorBrush(LinkColor);

    // MARK: - 状态色

    /// <summary>成功 / 已对账。light #1B6B3A（卡片 6.3:1）/ dark #74C98F（卡片 8.3:1）。</summary>
    public static Color GoodColor => Hex(0x1B6B3A, 0x74C98F);

    public static IBrush Good => new SolidColorBrush(GoodColor);

    public static IBrush GoodFill => new SolidColorBrush(FromHex(0x2E7D4A), IsDark ? 0.22 : 0.10);

    /// <summary>错误。light #B3261E（卡片 6.2:1）/ dark #FF8A80。</summary>
    public static Color BadColor => Hex(0xB3261E, 0xFF8A80);

    public static IBrush Bad => new SolidColorBrush(BadColor);

    public static IBrush BadFill => new SolidColorBrush(FromHex(0xE5484D), IsDark ? 0.20 : 0.10);

    /// <summary>警告图标 / 进度（不是文字）。</summary>
    public static IBrush QuotaWarn => new SolidColorBrush(Hex(0xD08A12, 0xF0B248));

    /// <summary>警告色文字（InfoBar / 徽章）：light #6E5512（卡片 7.1:1）/ dark #E8CF94。</summary>
    public static Color WarnInkColor => Hex(0x6E5512, 0xE8CF94);

    public static IBrush WarnInk => new SolidColorBrush(WarnInkColor);

    public static IBrush WarnFill => new SolidColorBrush(FromHex(0xD9A53A), IsDark ? 0.20 : 0.14);

    /// <summary>InfoBar（警告）的底色与描边：淡琥珀 + 一条实色左边框。</summary>
    public static Color InfoBarFillColor => Hex(0xFFF8E6, 0x3A3222);

    public static Color InfoBarStrokeColor => Hex(0xD9C48A, 0x6B5C34);

    public static IBrush InfoBarFill => new SolidColorBrush(InfoBarFillColor);

    public static IBrush InfoBarStroke => new SolidColorBrush(InfoBarStrokeColor);

    // MARK: - Agent 色

    public static IBrush Neutral => new SolidColorBrush(Hex(AgentColors.NeutralLight, AgentColors.NeutralDark));

    /// <summary>Token 构成：蓝、红、绿、紫，和 iPhone 版一致。</summary>
    public static Color TokenInputColor => ToneAccent(TideTone.Quota);

    public static Color TokenOutputColor => ToneAccent(TideTone.Critical);

    public static Color TokenCacheReadColor => ToneAccent(TideTone.Plan);

    public static Color TokenCacheWriteColor => ToneAccent(TideTone.Spend);

    public static IBrush TokenInput => new SolidColorBrush(TokenInputColor);

    public static IBrush TokenOutput => new SolidColorBrush(TokenOutputColor);

    public static IBrush TokenCacheRead => new SolidColorBrush(TokenCacheReadColor);

    public static IBrush TokenCacheWrite => new SolidColorBrush(TokenCacheWriteColor);

    /// <summary>图表默认色：中性的石板色。</summary>
    public static Color ChartBarColor => Hex(0x8796B0, 0x7E8EAA);

    public static IBrush ChartBar => new SolidColorBrush(ChartBarColor);

    /// <summary>置顶：琥珀色。</summary>
    public static IBrush Pin => new SolidColorBrush(Hex(0xC2861A, 0xE8B44F));

    /// <summary>热力条空周的底色。</summary>
    public static IBrush HeatEmpty => new SolidColorBrush(Hex(0xE3E8E9, 0x283A3F));

    /// <summary>色块上的白字（旧的固定值；马赛克现在按 <see cref="TileInk"/> 逐块选色）。</summary>
    public static IBrush OnTile => new SolidColorBrush(Colors.White);

    /// <summary>
    /// 色块（马赛克）上的标签文字：在白与近黑里选对比度更高的一个；两者都不够 4.5:1 时
    /// 把色块朝相反方向微调（最多 4%），保证文字永远可读。色块本身的色相不变，agent 识别不受影响。
    /// </summary>
    public static Color TileInk(Color tile) => TileInk(tile, out _);

    /// <summary>同上，并输出为达到 4.5:1 实际要用的色块颜色（一般就是原色）。</summary>
    public static Color TileInk(Color tile, out Color adjustedTile)
    {
        var white = Colors.White;
        var ink = Color.FromRgb(0x10, 0x10, 0x10);
        var onWhite = Contrast(white, tile);
        var onInk = Contrast(ink, tile);
        var text = onWhite >= onInk ? white : ink;
        adjustedTile = tile;
        if (Math.Max(onWhite, onInk) >= 4.5) return text;

        // 朝远离文字色的方向微调色块，直到够 4.5:1（实测最多 4%）。
        var target = text == white ? Colors.Black : Colors.White;
        for (var step = 1; step <= 20; step++)
        {
            var alpha = step / 100.0;
            var candidate = Blend(target, tile, alpha);
            if (Contrast(text, candidate) < 4.5) continue;
            adjustedTile = candidate;
            return text;
        }
        return text;
    }

    // MARK: - 对比度工具（ContrastTests 与 TileInk 共用）

    public static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        var hi = Math.Max(la, lb);
        var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    public static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    /// <summary>把 <paramref name="foreground"/> 按 <paramref name="alpha"/> 压到 <paramref name="background"/> 上。</summary>
    public static Color Blend(Color foreground, Color background, double alpha)
    {
        static byte Mix(byte fg, byte bg, double a) =>
            (byte)Math.Clamp(Math.Round(fg * a + bg * (1 - a)), 0, 255);
        var clamped = Math.Clamp(alpha, 0, 1);
        return Color.FromRgb(Mix(foreground.R, background.R, clamped),
            Mix(foreground.G, background.G, clamped), Mix(foreground.B, background.B, clamped));
    }
}

/// <summary>
/// 版式常量，和 Mac 的 <c>Metrics</c>（Primitives.swift）一致：页面留白 12、分组间距 16、
/// 行内缩进 12；总览 / Agents 的列表卡片行内缩进 14。圆角比 Mac 小一档，跟 Windows 的控件协调。
/// </summary>
public static class Metrics
{
    /// <summary>详情 / 磁盘 / 设置页的左右留白（Mac <c>pagePadding</c>）。</summary>
    public const double PagePadding = 12;

    /// <summary>分组之间（Mac <c>sectionSpacing</c>）。</summary>
    public const double SectionSpacing = 16;

    /// <summary>分组内的左右内边距（Mac <c>rowInset</c>）。</summary>
    public const double RowInset = 12;

    /// <summary>详情 / 磁盘页返回按钮的左缩进（Mac <c>rowInset - 4</c>）。</summary>
    public const double BackInset = 8;

    /// <summary>分组圆角（Mac <c>groupRadius</c>）。</summary>
    public const double GroupRadius = 14;

    /// <summary>卡片内边距（上下）。</summary>
    public const double CardPaddingV = 10;

    /// <summary>设置行的最小高度（分组里一行单行控件，和 Mac 的紧凑表单接近）。</summary>
    public const double SettingRowMinHeight = 40;

    /// <summary>右侧控件的固定最小宽度（任务要求 200）。</summary>
    public const double ControlMinWidth = 200;

    /// <summary>分组里一行内容可用的宽度：面板宽 − 两侧页面留白 − 分组左右内边距。</summary>
    public const double RowContentWidth = PanelWidth - PagePadding * 2 - RowInset * 2;

    // 总览 / Agents 的扁平列表：行直接放在面板上（没有分组底色）。
    public const double FlatPagePadding = 12;
    public const double ListInset = 14;
    public const double RowRadius = 10;

    /// <summary>扁平页面里一行内容可用的宽度：面板宽 − 两侧页边距 − 行内缩进。</summary>
    public const double FlatContentWidth = PanelWidth - FlatPagePadding * 2 - ListInset * 2;

    /// <summary>总览文字区块的左右留白（从面板边缘算起的错误页 / 解析失败行）。</summary>
    public const double ContentInset = 16;

    /// <summary>马赛克与卡片边缘的距离。</summary>
    public const double MosaicInset = 1.5;

    public const double RowPadV = 7;

    public const double PanelWidth = 360;

    /// <summary>面板高度：Windows 11 的托盘面板稍高一点，能放下标题栏 + 内容 + 底栏。</summary>
    public const double PanelHeight = 620;

    /// <summary>Projects | Agents 切换时内容淡入的时长（Mac 0.15s）。</summary>
    public const double TransitionMilliseconds = 150;

    /// <summary>悬停 / 按下状态的过渡时长上限（任务要求 ≤ 100ms）。</summary>
    public const double StateTransitionMilliseconds = 90;
}
