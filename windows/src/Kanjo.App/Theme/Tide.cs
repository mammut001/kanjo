using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>颜色有固定含义（和 iPhone 版一致）：花费紫、额度蓝、订阅 / 可清理绿；额度快用完时变黄、变红。</summary>
public enum TideTone
{
    Spend,
    Quota,
    Plan,
    Warning,
    Critical,
}

/// <summary>水格：一块淡色底加两层水，内容画在上面。</summary>
public static class Tide
{
    /// <summary>花费卡的水位只是装饰，固定不变。</summary>
    public const double SpendLevel = 0.42;

    public static TideTone Tone(QuotaLevel level) => level switch
    {
        QuotaLevel.Warning => TideTone.Warning,
        QuotaLevel.Critical => TideTone.Critical,
        _ => TideTone.Quota,
    };

    /// <summary>剩余百分比（0…100）；没有用量数据时为 null。</summary>
    public static double? Remaining(double? usedPercent) =>
        usedPercent is { } used ? Math.Clamp(100 - used, 0, 100) : null;

    /// <summary>「剩余 87%」；没有数据时是「—」。</summary>
    public static string RemainingText(double? usedPercent) => Remaining(usedPercent) is { } left
        ? L10n.TrL(null, "ios.quota.remaining_percent", $"{(int)Math.Round(left, MidpointRounding.AwayFromZero)}%")
        : "—";

    public static Border Card(TideTone tone, double? level, Control content, double radius = Metrics.GroupRadius,
        Thickness? padding = null)
    {
        content.Margin = padding ?? new Thickness(Metrics.ListInset, 12);
        return new Border
        {
            CornerRadius = new CornerRadius(radius),
            ClipToBounds = true,
            Child = new Panel { Children = { new TideWash(tone, level), content } },
        };
    }
}

/// <summary>色块加两层水。<c>level</c> 是水位 0…1；null 时不画水。</summary>
public sealed class TideWash : Control
{
    private const int Steps = 48;
    private readonly IBrush _wash;
    private readonly IBrush _water;
    private readonly double? _level;

    public TideWash(TideTone tone, double? level)
    {
        _wash = new SolidColorBrush(Palette.ToneWash(tone));
        _water = new SolidColorBrush(Palette.ToneAccent(tone), 0.13);
        _level = level;
        IsHitTestVisible = false;
    }

    /// <summary>空的时候也留一点底，满的时候留一点顶，波浪总看得见。</summary>
    public static double Shown(double level) => 0.06 + 0.88 * Math.Clamp(level, 0, 1);

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        context.DrawRectangle(_wash, null, new Rect(size));
        if (_level is not { } level) return;
        context.DrawGeometry(_water, null, Water(size, level, 0));
        context.DrawGeometry(_water, null, Water(size, level, 0.42));
    }

    private static StreamGeometry Water(Size size, double level, double shift)
    {
        var top = size.Height * (1 - Shown(level));
        var amplitude = Math.Min(5, size.Height * 0.04);
        var geometry = new StreamGeometry();
        using var draw = geometry.Open();
        draw.BeginFigure(new Point(0, size.Height), true);
        for (var step = 0; step <= Steps; step++)
        {
            var x = (double)step / Steps;
            draw.LineTo(new Point(size.Width * x, top + amplitude * Math.Sin((x + shift) * 2 * Math.PI)));
        }
        draw.LineTo(new Point(size.Width, size.Height));
        draw.EndFigure(true);
        return geometry;
    }
}

/// <summary>agent 的品牌标放在同色系的圆角方块里；没有品牌标的 agent 画色点。图和 iPhone 版是同一份。</summary>
public static class BrandTile
{
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.Ordinal);

    public static Control Create(string agent, double size = 28)
    {
        var fill = Palette.AgentColor(agent);
        Control mark = Mark(agent) is { } bitmap
            ? new Image { Source = bitmap, Width = size * 0.54, Height = size * 0.54, Stretch = Stretch.Uniform }
            : Ui.Dot(agent, size * 0.32);
        RenderOptions.SetBitmapInterpolationMode(mark, BitmapInterpolationMode.HighQuality);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.3),
            Background = new SolidColorBrush(fill, 0.15),
            VerticalAlignment = VerticalAlignment.Center,
            Child = mark,
        };
    }

    /// <summary>有品牌标的 agent；带 dark 的另有一张深色图。</summary>
    private static (string Name, bool HasDark)? Asset(string agent) => agent switch
    {
        "claude" => ("claude", false),
        "antigravity" => ("antigravity", false),
        "codex" => ("codex", true),
        "grok" or "grok_bot" => ("grok", true),
        "copilot" => ("copilot", true),
        "deepseek_harness" => ("deepseek", false),
        "kimicode" => ("moonshot", true),
        "qwen" or "qwenwork" => ("qwen", false),
        "minimax" => ("minimax", false),
        "trae" or "trae_cn" => ("trae", false),
        _ => null,
    };

    private static Bitmap? Mark(string agent)
    {
        if (Asset(agent) is not { } asset) return null;
        var file = asset.HasDark && Palette.IsDark ? $"brand-{asset.Name}-dark.png" : $"brand-{asset.Name}.png";
        if (Cache.TryGetValue(file, out var cached)) return cached;
        using var stream = AssetLoader.Open(new Uri($"avares://Kanjo/Assets/Brands/{file}"));
        // 原图 640px，只画十几个点：解码成小图，省内存。
        return Cache[file] = Bitmap.DecodeToWidth(stream, 64, BitmapInterpolationMode.HighQuality);
    }
}
