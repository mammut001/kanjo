using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 面板收起 / 重新弹出（Mac 的内容只在面板开着时存在）、分钟时钟、底栏高亮，
/// 以及自己的系统对话框开着时面板不收起。
/// </summary>
public sealed class PanelLifecycleTests : KanjoTestCase
{
    /// <summary>不跑任何 CLI 的磁盘数据源；清理会停住，直到测试放行。</summary>
    private sealed class BlockingDiskSource(DiskReport report) : IDiskSource
    {
        public ManualResetEventSlim Started { get; } = new();
        public ManualResetEventSlim Release { get; } = new();

        public DiskReport Load() => report;

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed,
            IReadOnlyList<string>? onlyPaths = null)
        {
            Started.Set();
            Release.Wait(TimeSpan.FromSeconds(10));
            throw new InvalidOperationException("stop");
        }
    }

    private static AppServices NewServices(IDiskSource? diskSource = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage(),
            diskSource: diskSource ?? new BlockingDiskSource(LoadDiskFixture()));
        services.LoadQuietly();
        return services;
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

    private static void HideAndShow(Window window)
    {
        window.Hide();
        Settle(window);
        window.Show();
        Settle(window);
    }

    [Fact]
    public void ReshowingThePanelBuildsAFreshPageForTheSameRoute()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var (panel, window) = Show(services, AppRoute.Agents);
            var first = Assert.IsType<AgentsPage>(panel.CurrentPage);
            services.DismissedQuotaRouteAgent = "claude";

            HideAndShow(window);

            var second = Assert.IsType<AgentsPage>(panel.CurrentPage);
            Assert.NotSame(first, second);
            Assert.Equal(AppRoute.Agents, panel.Route);
            Assert.Null(services.DismissedQuotaRouteAgent);
        });
    }

    [Fact]
    public void NavigatingWhileHiddenBuildsThePageOnlyOnce()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var (panel, window) = Show(services, AppRoute.Overview);
            window.Hide();
            Settle(window);

            panel.Navigate(AppRoute.Agents);
            var page = panel.CurrentPage;
            window.Show();
            Settle(window);

            Assert.Same(page, panel.CurrentPage);
        });
    }

    [Fact]
    public void TheMinuteClockRunsOnlyWhileTheWindowIsVisibleAndKeepsThePage()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var (panel, window) = Show(services, AppRoute.Overview);
            Assert.True(panel.IsClockRunning);

            var page = panel.CurrentPage;
            var ticks = 0;
            panel.ClockTicked += () => ticks++;
            panel.OnClockTick();
            Settle(window);
            Assert.Equal(1, ticks);
            Assert.Same(page, panel.CurrentPage);

            window.Hide();
            Settle(window);
            Assert.False(panel.IsClockRunning);
            window.Show();
            Settle(window);
            Assert.True(panel.IsClockRunning);
        });
    }

    [Fact]
    public void ADiskPageWithARunningCleanSurvivesReopening()
    {
        OnUi(() =>
        {
            var source = new BlockingDiskSource(LoadDiskFixture());
            var services = NewServices(source);
            services.Disk.RefreshBlocking();
            var (panel, window) = Show(services, AppRoute.Disk);
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);

            Exception? failure = null;
            var clean = new Thread(() =>
            {
                try
                {
                    services.Disk.Clean(["x"], null, confirmed: false);
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            clean.Start();
            Assert.True(source.Started.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(services.IsDiskCleanRunning);

            HideAndShow(window);
            Assert.Same(page, panel.CurrentPage);

            source.Release.Set();
            Assert.True(clean.Join(TimeSpan.FromSeconds(5)));
            Assert.NotNull(failure);
            Assert.False(services.IsDiskCleanRunning);

            HideAndShow(window);
            Assert.NotSame(page, panel.CurrentPage);
        });
    }

    private static bool Highlighted(PanelView panel, string tipKey)
    {
        var button = panel.GetVisualDescendants().OfType<Clickable>()
            .First(c => ToolTip.GetTip(c) as string == L10n.Tr(tipKey));
        return ((ISolidColorBrush)((Border)button.Child!).Background!).Color.A > 0;
    }

    [Fact]
    public void FooterHighlightFollowsTheRoute()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var (panel, window) = Show(services, AppRoute.Overview);
            Assert.False(Highlighted(panel, "menu.disk"));

            panel.Navigate(AppRoute.Disk);
            Settle(window);
            Assert.True(Highlighted(panel, "menu.disk"));
            Assert.False(Highlighted(panel, "menu.settings"));

            panel.Navigate(AppRoute.Overview);
            Settle(window);
            Assert.False(Highlighted(panel, "menu.disk"));
        });
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string? title, uint style,
        int x, int y, int width, int height, IntPtr owner, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    /// <summary>托盘点击时要拉到前面的是面板名下的对话框，不是被它禁用的面板（用真的 Win32 窗口验）。</summary>
    [Fact]
    public void TheDialogOwnedByADisabledWindowIsTheOneToBringForward()
    {
        if (!OperatingSystem.IsWindows()) return;
        const uint popup = 0x80000000, visible = 0x10000000, disabled = 0x08000000;
        const int toolWindow = 0x80, noActivate = 0x08000000;

        var owner = CreateWindowEx(toolWindow, "STATIC", null, popup | disabled, -32000, -32000, 1, 1,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, owner);
        try
        {
            Assert.Equal(IntPtr.Zero, PanelWindow.ModalPopup(owner));
            var dialog = CreateWindowEx(toolWindow | noActivate, "STATIC", null, popup | visible,
                -32000, -32000, 1, 1, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, dialog);
            Assert.Equal(dialog, PanelWindow.ModalPopup(owner));
        }
        finally
        {
            // 连同名下的弹窗一起销毁。
            DestroyWindow(owner);
        }
    }

    /// <summary>点托盘：开着对话框时焦点给对话框，否则（或对话框找不到时）给面板。</summary>
    [Fact]
    public void BringingThePanelForwardFocusesItsDialogWhileOneIsOpen()
    {
        OnUi(() =>
        {
            var window = new PanelWindow(NewServices());
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var dialog = new IntPtr(42);
                var focused = new List<string>();
                window.FindDialog = () => dialog;
                window.FocusDialog = handle => focused.Add($"dialog {handle}");
                window.FocusPanel = () => focused.Add("panel");

                window.BringForward();
                using (window.HoldOpen())
                {
                    window.BringForward();
                    dialog = IntPtr.Zero;
                    window.BringForward();
                }
                dialog = new IntPtr(42);
                window.BringForward();

                Assert.Equal(new[] { "panel", "dialog 42", "panel", "panel" }, focused);
            }
            finally
            {
                window.Close();
                WindowActivation.Reset();
            }
        });
    }

    [Fact]
    public void ThePanelStaysOpenWhileOneOfItsOwnDialogsHasTheFocus()
    {
        OnUi(() =>
        {
            var window = new PanelWindow(NewServices());
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                using (window.HoldOpen())
                {
                    window.OnFocusLost();
                    Assert.True(window.IsVisible);
                }
                Assert.False(window.IsHeldOpen);
                window.OnFocusLost();
                Assert.False(window.IsVisible);
            }
            finally
            {
                window.Close();
                WindowActivation.Reset();
            }
        });
    }

    /// <summary>悬停卡片和菜单是另外的系统窗口：点它们不算点到面板外面。</summary>
    [Fact]
    public void APressOnAPopupOfThePanelIsNotOutside()
    {
        if (!OperatingSystem.IsWindows()) return;
        var popup = CreateWindowEx(0, "STATIC", null, 0x80000000 /* WS_POPUP */, 0, 0, 10, 10, 0, 0, 0, 0);
        try
        {
            Assert.NotEqual(IntPtr.Zero, popup);
            Assert.True(PanelWindow.IsPanelOrPopup(popup, []));
            Assert.False(PanelWindow.IsPanelOrPopup(popup, [popup]));
            Assert.False(PanelWindow.IsPanelOrPopup(GetDesktopWindow(), []));
            Assert.False(PanelWindow.IsPanelOrPopup(IntPtr.Zero, []));
        }
        finally
        {
            DestroyWindow(popup);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    /// <summary>面板弹出却没拿到焦点（后台进程抢不到前台）：在外面点一下也要收起。</summary>
    [Fact]
    public void APanelThatNeverGotTheFocusClosesOnAPressOutside()
    {
        OnUi(() =>
        {
            var window = new PanelWindow(NewServices());
            Assert.Equal("Kanjo", window.Title);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();

                window.UnfocusedTick(focused: false, pressedOutside: false);
                Assert.True(window.IsVisible);
                using (window.HoldOpen())
                {
                    window.UnfocusedTick(focused: false, pressedOutside: true);
                    Assert.True(window.IsVisible);
                }
                // 已经有焦点：交给正常的失焦处理。
                window.UnfocusedTick(focused: true, pressedOutside: true);
                Assert.True(window.IsVisible);

                window.UnfocusedTick(focused: false, pressedOutside: true);
                Assert.False(window.IsVisible);
                // 点的如果是托盘图标，不能又弹开。
                Assert.True(window.WasRecentlyDismissed(10_000));
            }
            finally
            {
                window.Close();
                WindowActivation.Reset();
            }
        });
    }
}
