using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>几千行的列表只创建看得见的行，滚到哪里都有内容。</summary>
public sealed class LongListTests : KanjoTestCase
{
    private const int Count = 3000;

    private static AppServices NewServices(UsageReport report)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        settings.Set(SettingsKeys.SourceKind, "cli");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot"], TempDir(), new FakeBackgroundScheduler(),
            new FakeLogWatcherFactory(), new FakePowerMonitor(), loadCliReport: _ => report);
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

    [Fact]
    public void AllSessionsOfABigProjectAreCreatedOnDemand()
    {
        OnUi(() =>
        {
            var report = LoadFixture();
            var sample = report.Projects.SelectMany(p => p.SessionsDetail).First();
            var sessions = Enumerable.Range(0, Count)
                .Select(i => sample with { Id = $"s{i}", Title = $"Session {i}", Cost = i }).ToList();
            var state = new SessionListState { ShowAll = true, Sort = SessionList.SortKey.Cost };
            var list = new SessionList(NewServices(report), sessions, 0.8, "USD", "project:0:hover", state);
            var scroll = new ScrollViewer { Content = list };
            var window = TestWindows.Show(scroll, Metrics.PanelWidth, Metrics.PanelHeight);
            Settle(window);
            int Rows() => list.GetVisualDescendants().OfType<SessionRowView>().Count();
            Assert.InRange(Rows(), 5, 100);
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == $"Session {Count - 1}");

            for (var i = 0; i < 5; i++)
            {
                scroll.ScrollToEnd();
                Settle(window);
            }
            Assert.InRange(Rows(), 5, 100);
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Session 0");
            window.Close();
        });
    }

    [Fact]
    public void TheRecapProjectListIsCreatedOnDemand()
    {
        OnUi(() =>
        {
            var fixture = LoadFixture();
            var sample = fixture.Projects.OrderByDescending(p => p.Cost).First();
            var many = Enumerable.Range(0, Count).Select(i => sample with { Id = $"p{i}", Name = $"p{i}" }).ToList();
            var view = new RecapStudioView(NewServices(fixture with { Projects = many }));
            var window = TestWindows.Show(view, RecapStudioView.ViewSize.Width, RecapStudioView.ViewSize.Height);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (!(view.IsReady && view.CurrentImage is not null) && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
            Settle(window);
            Assert.InRange(view.GetVisualDescendants().OfType<CheckBox>().Count(), 3, 100);
            window.Close();
        });
    }
}
