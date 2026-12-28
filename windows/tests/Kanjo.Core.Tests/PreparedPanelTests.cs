using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>启动后空闲时先建好、还没弹出过的面板，以及收起着的面板不跟着数据重画。</summary>
public sealed class PreparedPanelTests : KanjoTestCase
{
    private static AppServices NewServices()
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        settings.Set(SettingsKeys.TimeRange, "all");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        services.LoadQuietly();
        return services;
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static List<TextBlock> Texts(PanelView panel) =>
        ((Control)panel.CurrentPage!).GetVisualDescendants().OfType<TextBlock>().ToList();

    [Fact]
    public void ThePreparedPanelIsLaidOutWithoutBeingShown()
    {
        OnUi(() =>
        {
            var window = new PanelWindow(NewServices());
            window.Prepare();

            Assert.False(window.IsVisible);
            Assert.False(window.Panel.IsClockRunning);
            var texts = Texts(window.Panel);
            Assert.True(texts.Count(t => t.Bounds is { Width: > 0, Height: > 0 }) > 20);

            var prepared = window.Panel.CurrentPage;
            window.Show();
            Settle(window);
            // 弹出时按那一刻重建：准备和点开之间可能隔了几个小时。
            Assert.NotSame(prepared, window.Panel.CurrentPage);
            Assert.True(window.Panel.IsClockRunning);
            Assert.Equal(texts.Count, Texts(window.Panel).Count);
            window.Close();
        });
    }

    [Fact]
    public void OpeningThePreparedPanelOnAnotherPageBuildsItOnce()
    {
        OnUi(() =>
        {
            var window = new PanelWindow(NewServices());
            window.Prepare();
            window.Panel.Navigate(AppRoute.Settings);
            var page = Assert.IsType<SettingsPage>(window.Panel.CurrentPage);
            window.Show();
            Settle(window);
            Assert.Same(page, window.Panel.CurrentPage);
            window.Close();
        });
    }

    [Fact]
    public void AClosedPanelIsRedrawnWhenItOpensNotWithEveryRefresh()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            var before = Texts(panel);
            var total = before.Select(t => t.Text).First(t => t?.StartsWith('$') == true);

            services.NotifyChanged();
            Settle(window);
            var open = Texts(panel);
            Assert.DoesNotContain(open[^1], before);

            window.Hide();
            Settle(window);
            services.Settings.Set(SettingsKeys.TimeRange, "custom:2026-10-20..2026-10-21");
            services.NotifyChanged();
            Settle(window);
            Assert.Equal(open, Texts(panel));

            window.Show();
            Settle(window);
            Assert.NotEqual(total, Texts(panel).Select(t => t.Text).First(t => t?.StartsWith('$') == true));
            window.Close();
        });
    }
}