using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 分段条（Agents 页的几种条、分享卡的条、token 条）：小段撑到最小宽度之后末尾的段不能被挤出条外，
/// 布局取整之后也不能伸出条外、不能把段间的空隙吃掉。
/// </summary>
public sealed class SegmentFitTests : KanjoTestCase
{
    /// <summary>看得见的段都在条内，相邻两段之间至少空一个设备像素。</summary>
    private static void AssertSegmentsFit(Panel bar, double scale = 1)
    {
        var width = bar.Bounds.Width;
        var shown = bar.Children.Where(c => c.Bounds.Width > 0).Select(c => c.Bounds).ToList();
        var layout = $"scale {scale}, bar {width}: " +
                     string.Join(" ", shown.Select(b => $"[{b.X:0.###},{b.Right:0.###}]"));

        Assert.NotEmpty(shown);
        Assert.True(shown[^1].Right <= width + 1e-6, $"past the end. {layout}");
        for (var i = 1; i < shown.Count; i++)
            Assert.True(shown[i].X - shown[i - 1].Right >= 1 / scale - 1e-6, $"no gap before segment {i}. {layout}");
    }

    private static void AssertEverySegmentShows(Panel bar, double width, double minWidth)
    {
        Assert.Equal(width, bar.Bounds.Width);
        AssertSegmentsFit(bar);
        Assert.All(bar.Children, c => Assert.True(c.Bounds.Width >= minWidth, $"width = {c.Bounds.Width}"));
    }

    private static Panel AgentBar(IReadOnlyList<double> weights, double height, double gap, double minWidth)
    {
        var segments = weights
            .Select(w => (Weight: w, Brush: (IBrush)Brushes.Red, Tip: (string?)null, OnClick: (Action?)null))
            .ToList();
        var type = typeof(AgentsPage).GetNestedType("ProportionBarControl", BindingFlags.NonPublic)!;
        return (Panel)Activator.CreateInstance(type, segments, height, gap, minWidth)!;
    }

    private static List<Panel> BarsIn(Visual root, string typeName) =>
        root.GetVisualDescendants().OfType<Panel>().Where(p => p.GetType().Name == typeName).ToList();

    [Theory]
    [InlineData(1.5, 2)]
    [InlineData(1, 2)]
    [InlineData(1.5, 3)]
    public void TheAgentBarsKeepTheirTrailingSegments(double gap, double minWidth)
    {
        OnUi(() =>
        {
            var bar = AgentBar([99_000_000, 1, 1, 1], 8, gap, minWidth);

            bar.Measure(new Size(300, 8));
            bar.Arrange(new Rect(0, 0, 300, 8));

            AssertEverySegmentShows(bar, 300, minWidth);
        });
    }

    [Fact]
    public void TheShareImageBarKeepsItsTrailingSegments()
    {
        OnUi(() =>
        {
            var summary = ShareSummary.Build(LoadFixture(), "all", Ts("2026-01-01T00:00:00Z"));
            var template = summary.AgentRows[0];
            var rows = new long[] { 99_000_000, 1, 1, 1 }
                .Select((tokens, i) => template with { Agent = $"agent{i}", Label = $"Agent {i}", Tokens = tokens })
                .ToList();
            var view = new ShareImageView(summary with { AgentRows = rows });
            TestWindows.ShowSizedToContent(view);
            view.Measure(Size.Infinity);
            view.Arrange(new Rect(view.DesiredSize));

            var bar = BarsIn(view, "ShareProportionBar").Single();
            Assert.Equal(4, bar.Children.Count);
            AssertEverySegmentShows(bar, bar.Bounds.Width, 2);
        });
    }

    [Fact]
    public void TheBarsDrawnFromTheSampleReportKeepTheirGaps()
    {
        OnUi(() =>
        {
            var services = new AppServices(Settings, ["--snapshot", "--data", FixturePath], TempDir());
            services.LoadQuietly();
            var page = new AgentsPage(services, null, snapshot: true);
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
            window.UpdateLayout();
            var pageBars = BarsIn(page, "ProportionBarControl");
            Assert.NotEmpty(pageBars);
            Assert.All(pageBars, bar => AssertSegmentsFit(bar));

            var view = new ShareImageView(ShareSummary.Build(LoadFixture(), "all", Ts("2026-01-01T00:00:00Z")));
            TestWindows.ShowSizedToContent(view).UpdateLayout();
            AssertSegmentsFit(BarsIn(view, "ShareProportionBar").Single());
        });
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void NoBarLosesAGapOrRunsPastItsEndAtAnyDisplayScale(double scale)
    {
        OnUi(() =>
        {
            var template = ShareSummary.Build(LoadFixture(), "all", Ts("2026-01-01T00:00:00Z")).AgentRows[0];
            var shareType = typeof(ShareImageView).GetNestedType("ShareProportionBar", BindingFlags.NonPublic)!;

            // 三等分、一大三小，再加固定种子的随机组合；宽度取页面上实际出现的几种和几个零头。
            var random = new Random(20261219);
            var mixes = new List<double[]> { new double[] { 1, 1, 1 }, new double[] { 99_000_000, 1, 1, 1 } };
            for (var i = 0; i < 60; i++)
            {
                mixes.Add(Enumerable.Range(0, random.Next(2, 10))
                    .Select(_ => Math.Floor(Math.Pow(10, random.NextDouble() * 4)))
                    .ToArray());
            }
            double[] widths = [300, 312, 294, 129, 313, 327.5];

            var bars = new List<Panel>();
            var stack = new StackPanel();
            void Add(Panel bar, double width)
            {
                bars.Add(bar);
                stack.Children.Add(new Border
                {
                    Width = width,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = bar,
                });
            }

            for (var i = 0; i < mixes.Count; i++)
            {
                var mix = mixes[i];
                var width = widths[i % widths.Length];
                Add(AgentBar(mix, 8, 1.5, 2), width);
                Add(AgentBar(mix, 3.5, 1, 2), width);
                Add(AgentBar(mix, 7, 1.5, 3), width);

                var rows = mix.Select((w, n) => template with { Agent = $"agent{n}", Tokens = (long)w }).ToList();
                Add((Panel)Activator.CreateInstance(shareType, [rows])!, width);

                var total = mix.Sum();
                Add(new TokenBarControl(mix
                    .Select((w, n) => (w / total, (IBrush)Brushes.Red, "", n.ToString()))
                    .ToList()), width);
            }

            var window = TestWindows.Show(stack, 400, 600);
            TestWindows.SetScaling(window, scale);

            Assert.All(bars, bar => AssertSegmentsFit(bar, scale));
        });
    }

    [Fact]
    public void FittedWidthsFillTheTrackExactlyAndSkipEmptySegments()
    {
        var widths = AgentSummary.FittedSegmentWidths(300, [99_000_000, 0, 1, 1], 1.5, 2);
        Assert.Equal(new[] { 293.0, 0, 2, 2 }, widths);

        // 本来就放得下时和 SegmentWidths 一样。
        Assert.Equal(
            AgentSummary.SegmentWidths(300, [3, 2, 1]),
            AgentSummary.FittedSegmentWidths(300, [3, 2, 1]));
    }

    [Fact]
    public void WhenTheWidestSegmentCannotAbsorbTheExcessTheNextOnesGiveWayToo()
    {
        // 20 段一样宽（4.9）+ 20 段很小的：最宽的一段扣到 2 也只有 2.9，远不够 38。
        var weights = Enumerable.Repeat(4.9, 20).Concat(Enumerable.Repeat(0.1, 20)).ToList();

        var widths = AgentSummary.FittedSegmentWidths(139, weights, 1, 2);

        Assert.True(widths.Sum() + 39 <= 139 + 1e-6, $"total = {widths.Sum() + 39}");
        Assert.All(widths, w => Assert.True(w >= 2 - 1e-9, $"width = {w}"));
    }
}
