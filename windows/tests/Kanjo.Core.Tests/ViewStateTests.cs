using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 数据刷新和页面内重建不能丢掉用户的视图状态：展开的段、排序、滚动位置、敲了一半的设置
/// （Mac 上是 <c>@State</c>，只在换页时重置）。
/// </summary>
public sealed class ViewStateTests : KanjoTestCase
{
    private static AppServices NewServices(string? diskPath = null, Action<AppSettings>? configure = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        configure?.Invoke(settings);
        L10n.Store = settings;
        L10n.ResetCache();
        var args = new List<string> { "--snapshot", "--data", FixturePath };
        if (diskPath is not null)
        {
            args.Add("--disk-data");
            args.Add(diskPath);
        }
        var services = new AppServices(settings, args.ToArray(), TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        services.LoadQuietly();
        return services;
    }

    private static string FreshDiskFile()
    {
        var root = DefaultPaths.RepoRoot ?? throw new InvalidOperationException("repo root unavailable");
        var text = File.ReadAllText(Path.Combine(root, "ui", "fixtures", "disk-sample.json"));
        var stamped = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        text = text.Replace("\"generated_at\": \"2026-10-25T10:00:00Z\"",
            "\"generated_at\": \"" + stamped + "\"", StringComparison.Ordinal);
        var path = Path.Combine(TempDir(), "disk.json");
        File.WriteAllText(path, text);
        return path;
    }

    private static (PanelView Panel, Window Window) Show(AppServices services, AppRoute route)
    {
        var panel = new PanelView(services, route);
        var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
        Settle(window);
        return (panel, window);
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void Press(Control control) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

    [Fact]
    public void DiskPageScrollsAndKeepsItsOffsetAcrossTicksAndRescans()
    {
        OnUi(() =>
        {
            var services = NewServices(FreshDiskFile());
            services.Disk.RefreshBlocking();
            var (panel, window) = Show(services, AppRoute.Disk with { Anchor = RouteAnchors.DiskExpanded });
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            var scroll = page.GetVisualDescendants().OfType<ScrollPage>().Single();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height,
                $"extent {scroll.Extent.Height} viewport {scroll.Viewport.Height}");

            scroll.Offset = new Vector(0, 80);
            Settle(window);
            Assert.Equal(80, scroll.Offset.Y);

            // 条目的勾选框没有文字（带文字的是「自动清理已合并的工作树」开关）。
            page.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsEnabled && c.Content is null).IsChecked = true;
            Settle(window);
            Assert.NotEmpty(page.Selected);
            Assert.Same(scroll, page.GetVisualDescendants().OfType<ScrollPage>().Single());
            Assert.Equal(80, scroll.Offset.Y);

            services.Disk.RefreshBlocking();
            Settle(window);
            Assert.Equal(80, scroll.Offset.Y);
        });
    }

    /// <summary>点击 agent 行和 Mac 一样把详情卡钉在面板旁边（页面里不内联展开）：刷新不掉，Esc 和再点一次收起。</summary>
    [Fact]
    public void PinnedAgentCardStaysOpenAcrossARefreshAndEscUnpinsIt()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var (panel, window) = Show(services, AppRoute.Agents);
            var page = Assert.IsType<AgentsPage>(panel.CurrentPage);
            var label = services.Report!.AgentLabels()["claude"];
            Clickable Row() => page.GetVisualDescendants().OfType<Clickable>()
                .First(c => c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label));
            var cardId = RouteAnchors.AgentsExpandedPrefix + "claude";

            Press(Row());
            Settle(window);
            Assert.Equal("claude", page.ExpandedAgent);
            Assert.Equal(cardId, panel.Hover.ShownId);
            Assert.True(panel.Hover.IsPinned);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == L10n.Tr("agents.detail.tokens").ToUpperInvariant());

            services.NotifyChanged();
            Settle(window);
            Assert.Same(page, panel.CurrentPage);
            Assert.Equal("claude", page.ExpandedAgent);
            Assert.Equal(cardId, panel.Hover.ShownId);
            Assert.True(panel.Hover.IsPinned);

            // 点过之后原来那一行已经重建（焦点跟着没了），Esc 从窗口上发也要能收起。
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Settle(window);
            Assert.Null(page.ExpandedAgent);
            Assert.Null(panel.Hover.ShownId);

            Press(Row());
            Settle(window);
            Assert.True(panel.Hover.IsPinned);
            Press(Row());
            Settle(window);
            Assert.Null(page.ExpandedAgent);
            Assert.Null(panel.Hover.ShownId);
        });
    }

    [Fact]
    public void ShownHiddenProjectsStayShownAcrossARefresh()
    {
        OnUi(() =>
        {
            var hidden = LoadFixture().Projects.OrderByDescending(p => p.Cost).First().Id;
            var services = NewServices(configure: s => s.Set(SettingsKeys.HiddenProjects, hidden));
            var (panel, window) = Show(services, AppRoute.Overview);
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);
            Press(page.GetVisualDescendants().OfType<Clickable>()
                .First(c => (c.Child as TextBlock)?.Text == L10n.Tr("common.show")));
            Settle(window);

            services.NotifyChanged();
            Settle(window);

            Assert.Same(page, panel.CurrentPage);
            Assert.Contains(page.GetVisualDescendants().OfType<Clickable>(),
                c => (c.Child as TextBlock)?.Text == L10n.Tr("common.hide"));
        });
    }

    [Fact]
    public void SessionSortStaysAcrossARefresh()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var project = services.Report!.Projects.OrderByDescending(p => p.Cost).First();
            var (panel, window) = Show(services, AppRoute.Project(project.Id, 0));
            var page = Assert.IsType<ProjectDetailPage>(panel.CurrentPage);
            Press(page.GetVisualDescendants().OfType<Clickable>()
                .First(c => ToolTip.GetTip(c) as string == L10n.Tr("session.sort.descending")));
            Settle(window);

            services.NotifyChanged();
            Settle(window);

            Assert.Same(page, panel.CurrentPage);
            Assert.Contains(page.GetVisualDescendants().OfType<Clickable>(),
                c => ToolTip.GetTip(c) as string == L10n.Tr("session.sort.ascending"));
        });
    }

    [Fact]
    public void HalfTypedSettingAndFocusSurviveARefresh()
    {
        OnUi(() =>
        {
            var services = NewServices(configure: s =>
            {
                s.Set(SettingsKeys.FamilyReportEnabled, true);
                s.Set(SettingsKeys.FamilyReportMode, "join");
            });
            // 默认的 General 分页没有输入框；家庭用量的服务器地址在 Sync 分页。
            var (panel, window) = Show(services, AppRoute.Settings with { Anchor = SettingsTab.Sync.Anchor() });
            var page = Assert.IsType<SettingsPage>(panel.CurrentPage);
            var box = page.GetVisualDescendants().OfType<TextBox>()
                .First(t => t.Tag is Ui.FieldTag && t.IsEffectivelyEnabled);
            var key = ((Ui.FieldTag)box.Tag!).Key;
            Assert.True(box.Focus());
            box.Text = "half-typed";
            Settle(window);

            services.NotifyChanged();
            Settle(window);

            Assert.Same(page, panel.CurrentPage);
            var after = page.GetVisualDescendants().OfType<TextBox>()
                .Single(t => t.Tag is Ui.FieldTag tag && tag.Key == key);
            Assert.Equal("half-typed", after.Text);
            Assert.True(after.IsFocused);
        });
    }
}
