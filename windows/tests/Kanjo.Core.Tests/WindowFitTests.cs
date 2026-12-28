using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>屏幕放不下时缩小窗口：底部的按钮不能掉到任务栏后面。</summary>
public sealed class WindowFitTests : KanjoTestCase
{
    [Theory]
    [InlineData(1920, 1040, 1.0, 720)] // 1080p, 100%
    [InlineData(1920, 1008, 1.5, 640)] // 1080p, 150%
    [InlineData(1366, 728, 1.0, 696)]
    [InlineData(1366, 718, 1.25, 542)]
    public void ACenteredWindowStaysInsideTheWorkingArea(int width, int height, double scaling, double expected)
    {
        var work = new ScreenRect(100, 40, width, height);
        var fit = WindowFit.Center(work, 860, 720, scaling);

        Assert.Equal(860, fit.Width);
        Assert.Equal(expected, fit.Height);
        Assert.InRange(fit.X, work.X, work.Right - (int)(fit.Width * scaling));
        Assert.InRange(fit.Y, work.Y, work.Bottom - (int)((fit.Height + WindowFit.TitleBarDip) * scaling));
    }

    [Fact]
    public void ThePanelKeepsItsHeightUnlessTheScreenIsTooSmall()
    {
        const double margins = 2 * TrayPanelPlacement.EdgeMarginDip;
        Assert.Equal(620, WindowFit.Length(620, 728, 1.0, margins));
        Assert.Equal(620, WindowFit.Length(620, 1008, 1.5, margins));
        Assert.Equal(550, WindowFit.Length(620, 718, 1.25, margins));
    }

    [Fact]
    public void ShortWindowsKeepTheirBottomButtonsVisible()
    {
        OnUi(() =>
        {
            var settings = AppSettings.InMemory();
            settings.Set(SettingsKeys.AppLanguage, "en");
            L10n.Store = settings;
            L10n.ResetCache();
            var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir());
            services.LoadQuietly();

            var recap = new RecapStudioView(services) { Height = 540 };
            var window = TestWindows.Show(recap, RecapStudioView.ViewSize.Width, 540);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (recap.CurrentOptions is null && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
            window.UpdateLayout();
            AssertInside(window, L10n.Tr("recap.copy"));
            AssertInside(window, L10n.Tr("recap.save"));

            var panel = new PanelView(services, AppRoute.Overview) { Height = 500 };
            var panelWindow = TestWindows.Show(panel, Metrics.PanelWidth, 500);
            panelWindow.UpdateLayout();
            AssertInside(panelWindow, L10n.Tr("menu.quit"));
        });
    }

    private static readonly ScreenArea Hd = new(new ScreenRect(0, 0, 1920, 1040), 1.0);

    [Fact]
    public void AWindowStaysWhereItWasIfItStillFits()
    {
        var left = new ScreenArea(new ScreenRect(-1920, 0, 1920, 1040), 1.0);
        Assert.Equal((860, 720, 300, 200), WindowFit.Place([Hd, left], left, 860, 720, new ScreenRect(300, 200, 860, 752)));
        // 左上角在另一块屏幕上，但大半个窗口在这块上：还是留在这块。
        Assert.Equal((860, 720, 0, 60), WindowFit.Place([Hd, left], left, 860, 720, new ScreenRect(-40, 60, 860, 752)));
    }

    [Fact]
    public void AWindowThatNoLongerFitsMovesBackInside()
    {
        // 拖得太低。
        Assert.Equal((860, 720, 300, 288), WindowFit.Place([Hd], Hd, 860, 720, new ScreenRect(300, 700, 860, 752)));
        // 居中之后把 1080p 从 100% 调到 150%：窗口变大，要往上挪，也要变矮。
        var scaled = new ScreenArea(new ScreenRect(0, 0, 1920, 1008), 1.5);
        Assert.Equal((860, 640, 530, 0), WindowFit.Place([scaled], scaled, 860, 720, new ScreenRect(530, 144, 860, 752)));
    }

    [Fact]
    public void AWindowWhoseScreenIsGoneIsCenteredAgain()
    {
        Assert.Equal((860, 720, 530, 144), WindowFit.Place([Hd], Hd, 860, 720, new ScreenRect(2500, 100, 860, 752)));
        Assert.Equal((860, 720, 530, 144), WindowFit.Place([], Hd, 860, 720, null));
    }

    /// <summary>真的窗口：第一次、拖低之后、屏幕变小之后重新打开，都整个留在工作区里。</summary>
    [Fact]
    public void TheRecapWindowIsPlacedInsideTheWorkingAreaEveryTime()
    {
        OnUi(() =>
        {
            var window = new RecapWindow(Services());
            window.Place([Hd], Hd);
            Assert.Equal((530, 144, 720.0), (window.Position.X, window.Position.Y, window.Height));

            window.Position = new PixelPoint(300, 700);
            window.Place([Hd], Hd);
            Assert.Equal((300, 288), (window.Position.X, window.Position.Y));

            var small = new ScreenArea(new ScreenRect(0, 0, 1024, 600), 1.0);
            window.Place([small], small);
            Assert.Equal((164, 0), (window.Position.X, window.Position.Y));
            Assert.Equal(568, window.Height);
            Assert.Equal(568, ((Control)window.Content!).Height);
        });
    }

    [Fact]
    public void ThePanelShrinksOnASmallScreen()
    {
        OnUi(() =>
        {
            var panel = new PanelWindow(Services());
            var bounds = new ScreenRect(0, 0, 1366, 768);
            var work = new ScreenRect(0, 0, 1366, 718);
            panel.PlaceOn(bounds, work, 1.25);
            Assert.Equal(550, panel.Height);
            Assert.InRange(panel.Position.Y, 0, work.Bottom - (int)(panel.Height * 1.25));

            panel.PlaceOn(bounds, work, 1.0);
            Assert.Equal(PanelView.PanelHeight, panel.Height);
        });
    }

    private static AppServices Services()
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        return new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir());
    }

    private static void AssertInside(Window window, string label)
    {
        var control = window.GetVisualDescendants().OfType<Control>().First(c =>
            ToolTip.GetTip(c) as string == label || c is TextBlock { Text: var text } && text == label);
        var bottom = control.TranslatePoint(new Point(0, control.Bounds.Height), window)!.Value.Y;
        Assert.InRange(bottom, 1, window.Bounds.Height);
    }
}