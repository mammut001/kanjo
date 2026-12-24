using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 项目页 token 构成条的悬停卡。Mac <c>ProjectDetailView.tokenBar</c> 给每一段和整条都挂了
/// <c>.hoverCard</c>，但外层的 <c>anchorPreference</c> 会整个替换掉各段给出的值，
/// 所以实际看到的只有整条那张不高亮的卡。
/// </summary>
public sealed class TokenBarHoverTests : KanjoTestCase
{
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        using var stop = DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(milliseconds));
        Dispatcher.UIThread.PushFrame(frame);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void HoveringASegmentShowsTheWholeBarCardWithoutHighlight()
    {
        OnUi(() =>
        {
            var settings = AppSettings.InMemory();
            settings.Set(SettingsKeys.AppLanguage, "en");
            L10n.Store = settings;
            L10n.ResetCache();
            var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir(),
                new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor());
            services.LoadQuietly();

            var project = services.Report!.Projects.OrderByDescending(p => p.Cost).First();
            var panel = new PanelView(services, AppRoute.Project(project.Id, 0));
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var bar = panel.GetVisualDescendants().OfType<TokenBarControl>().Single();
            bar.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var segment = bar.Children[0];
            window.MouseMove(segment.TranslatePoint(new Point(segment.Bounds.Width / 2, 2), window)!.Value);
            Pump(600);

            var rows = ((StackPanel)panel.Hover.SideCardContent!).Children.Skip(1).Select(c => c.Opacity);
            Assert.Equal([1d, 1, 1, 1], rows);
        });
    }
}
