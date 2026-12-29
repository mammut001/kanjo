using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>启动后空闲时先建好、还没弹出过的面板，以及收起着的面板不跟着数据重画。</summary>
public sealed class PreparedPanelTests : KanjoTestCase
{
    private static AppServices NewServices(bool load = true)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        settings.Set(SettingsKeys.TimeRange, "all");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage());
        if (load) services.LoadQuietly();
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
    public void TheSpinnerStopsWhenThePanelIsClosedWhileLoading()
    {
        OnUi(() =>
        {
            var snapshot = Motion.Snapshot;
            Motion.Snapshot = false;
            try
            {
                var services = NewServices(load: false);
                var window = new PanelWindow(services);
                window.Show();
                Settle(window);
                var page = window.GetVisualDescendants().OfType<LoadingPage>().Single();
                var turn = Assert.IsType<RotateTransform>(
                    page.GetVisualDescendants().OfType<Kanjo.App.Spinner>().Single().Child!.RenderTransform);
                Assert.True(Turns(turn, 10_000), "the spinner turns while the panel is open");

                // 还在加载就收起：之后数据到了，收起着的面板不重画，加载页会一直挂到下次弹出。
                window.Hide();
                services.LoadQuietly();
                services.NotifyChanged();
                Settle(window);
                Assert.Same(page, window.GetVisualDescendants().OfType<LoadingPage>().Single());
                Assert.False(Turns(turn, 400), "the spinner rests while the panel is closed");

                window.Show();
                Settle(window);
                Assert.Empty(window.GetVisualDescendants().OfType<LoadingPage>());
                window.Close();
            }
            finally
            {
                Motion.Snapshot = snapshot;
            }
        });
    }

    /// <summary>角度在 <paramref name="milliseconds"/> 之内有没有变（一变就返回）。</summary>
    private static bool Turns(RotateTransform turn, int milliseconds)
    {
        var turned = false;
        var frame = new DispatcherFrame();
        turn.PropertyChanged += OnTurned;
        using var stop = new Timer(_ => frame.Continue = false, null, milliseconds, Timeout.Infinite);
        Dispatcher.UIThread.PushFrame(frame);
        turn.PropertyChanged -= OnTurned;
        return turned;

        void OnTurned(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != RotateTransform.AngleProperty) return;
            turned = true;
            frame.Continue = false;
        }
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