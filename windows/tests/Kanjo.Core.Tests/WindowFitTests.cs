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

    private static void AssertInside(Window window, string label)
    {
        var control = window.GetVisualDescendants().OfType<Control>().First(c =>
            ToolTip.GetTip(c) as string == label || c is TextBlock { Text: var text } && text == label);
        var bottom = control.TranslatePoint(new Point(0, control.Bounds.Height), window)!.Value.Y;
        Assert.InRange(bottom, 1, window.Bounds.Height);
    }
}