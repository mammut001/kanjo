using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Kanjo.App.Views;
using Kanjo.Core;

namespace Kanjo.App;

/// <summary>一张渲染好的分享图：PNG 字节，以及自上而下的 BGRA8888（给剪贴板的 CF_DIB）。</summary>
public sealed record ShareRender(byte[] Png, byte[] Bgra, int Width, int Height);

/// <summary>
/// 把 <see cref="ShareImageView"/> 画成 2 倍 PNG。
/// 卡片必须挂进一个窗口（TopLevel）再画，文字才会有字形；窗口放在屏幕外，避免挡住正在看的面板。
/// <c>--share-image</c> 走 headless，和 <see cref="SnapshotRunner"/> 一样。
/// </summary>
public static class ShareImageRunner
{
    public const double Scale = 2;

    /// <summary>在 UI 线程上调用。失败返回 null，不抛给界面。</summary>
    public static ShareRender? Render(ShareSummary summary) =>
        Render(() => new ShareImageView(summary), ShareImageView.CardWidth);

    /// <summary>
    /// 单个 agent 的详情卡分享图。范围内没有这个 agent 时返回 null。
    /// 「花费去向」不列用户隐藏的项目。
    /// </summary>
    public static ShareRender? RenderAgent(
        UsageReport report,
        string? rangeRaw,
        string agent,
        DateTimeOffset now,
        IReadOnlySet<string>? hiddenProjects = null)
    {
        var view = AgentShareView.Prepare(report, rangeRaw, agent, now, hiddenProjects);
        return view is null ? null : Render(view, AgentShareView.CardWidth);
    }

    private static ShareRender? Render(Func<Border> build, double cardWidth)
    {
        Window? window = null;
        // 分享图固定深色：色板的画笔在造控件时取色，所以只在这一段里切到 dark。
        var wasDark = Palette.IsDark;
        Palette.IsDark = true;
        try
        {
            var view = build();
            window = new Window
            {
                SystemDecorations = SystemDecorations.None,
                ShowActivated = false,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                RequestedThemeVariant = ThemeVariant.Dark,
                Width = cardWidth,
                Height = 800,
                Content = view,
                Position = new PixelPoint(-100000, -100000),
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            view.Measure(new Size(cardWidth, double.PositiveInfinity));
            var height = view.DesiredSize.Height;
            if (!double.IsFinite(height) || height < 40)
            {
                Trace.WriteLine($"kanjo: share image measured {height}");
                return null;
            }

            window.Width = cardWidth;
            window.Height = height;
            view.Height = height;
            window.UpdateLayout();
            view.Measure(new Size(cardWidth, height));
            view.Arrange(new Rect(0, 0, cardWidth, height));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var pixelW = (int)Math.Round(cardWidth * Scale);
            var pixelH = (int)Math.Round(height * Scale);
            using var bitmap = new RenderTargetBitmap(new PixelSize(pixelW, pixelH), new Vector(96 * Scale, 96 * Scale));
            bitmap.Render(view);

            using var stream = new MemoryStream();
            bitmap.Save(stream);
            var png = stream.ToArray();
            if (png.Length < 32)
            {
                Trace.WriteLine($"kanjo: share image png {png.Length} bytes");
                return null;
            }

            var bgra = ReadBgra(bitmap, pixelW, pixelH);
            if (!bgra.Any(b => b != 0))
            {
                Trace.WriteLine("kanjo: share image blank");
                return null;
            }
            return new ShareRender(png, bgra, pixelW, pixelH);
        }
        catch (Exception e)
        {
            Trace.WriteLine($"kanjo: share render failed: {e}");
            return null;
        }
        finally
        {
            Palette.IsDark = wasDark;
            if (window is not null)
            {
                window.Content = null;
                window.Close();
            }
        }
    }

    /// <summary>
    /// <c>--share-image &lt;out.png&gt; --data &lt;json&gt; [--share-range &lt;raw&gt;] [--share-agent &lt;id&gt;]</c>。
    /// 语言用启动时已经选好的设置（和 <c>--snapshot</c> 同一个 <c>kanjo-preview</c>）。
    /// 「现在」钉在报告的 <c>generated_at</c>，这样同一份数据每次出的图一致。命令行不套隐藏项目。
    /// </summary>
    public static int Run(string outputPath, string[] args)
    {
        var dataPath = DefaultPaths.FlagValue("--data", args);
        if (string.IsNullOrEmpty(dataPath))
        {
            Console.Error.WriteLine("Error: --data <file> required");
            return 1;
        }

        UsageReport report;
        try
        {
            report = ReportDecoder.Decode(File.ReadAllBytes(dataPath));
        }
        catch (Exception e)
        {
            Trace.WriteLine($"kanjo: share data failed: {e.Message}");
            Console.Error.WriteLine("Error: Failed to load data");
            return 1;
        }

        var previousRoot = L10n.ResourcesRoot;
        try
        {
            AppSetup.ConfigureHeadless("dark");
            L10n.ResetCache();

            var range = DefaultPaths.FlagValue("--share-range", args);
            if (string.IsNullOrEmpty(range))
            {
                range = (L10n.Store as AppSettings)?.Str(SettingsKeys.TimeRange, SettingsDefaults.TimeRange)
                    ?? SettingsDefaults.TimeRange;
            }

            var now = ReportDates.ParseTimestamp(report.GeneratedAt) ?? DateTimeOffset.UtcNow;
            var agent = DefaultPaths.FlagValue("--share-agent", args);
            var image = string.IsNullOrEmpty(agent)
                ? Render(ShareSummary.Build(report, range, now))
                : RenderAgent(report, range, agent, now);
            if (image is null)
            {
                Console.Error.WriteLine("Error: Failed to render image");
                return 1;
            }

            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(outputPath, image.Png);
            Console.WriteLine($"Rendered to {outputPath}");
            return 0;
        }
        catch (Exception e)
        {
            Trace.WriteLine($"kanjo: share image failed: {e.Message}");
            Console.Error.WriteLine("Error: Failed to render image");
            return 1;
        }
        finally
        {
            L10n.ResourcesRoot = previousRoot;
        }
    }

    /// <summary>自上而下的 BGRA8888。渲染目标读不出来时，把 PNG 再解码一次。</summary>
    private static byte[] ReadBgra(Bitmap bitmap, int width, int height)
    {
        var direct = TryCopy(bitmap, width, height);
        if (direct.Any(b => b != 0)) return direct;

        try
        {
            using var stream = new MemoryStream();
            bitmap.Save(stream);
            stream.Position = 0;
            using var decoded = WriteableBitmap.Decode(stream);
            if (decoded.PixelSize.Width != width || decoded.PixelSize.Height != height) return direct;
            var decodedPixels = TryCopy(decoded, width, height);
            return decodedPixels.Any(b => b != 0) ? decodedPixels : direct;
        }
        catch (Exception e)
        {
            Trace.WriteLine($"kanjo: share pixels failed: {e.Message}");
            return direct;
        }
    }

    private static byte[] TryCopy(Bitmap bitmap, int width, int height)
    {
        if (width <= 0 || height <= 0) return [];
        var stride = width * 4;
        var bgra = new byte[stride * height];
        var handle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, width, height), handle.AddrOfPinnedObject(), bgra.Length, stride);
            return bgra;
        }
        catch (Exception e)
        {
            Trace.WriteLine($"kanjo: share pixels failed: {e.Message}");
            return [];
        }
        finally
        {
            handle.Free();
        }
    }
}
