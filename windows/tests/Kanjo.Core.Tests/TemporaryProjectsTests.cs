using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>一次性目录的识别（用例和 Mac 的 <c>TemporaryProjectsTests.swift</c> 相同）和总览里的「临时」分组。</summary>
public sealed class TemporaryProjectsTests : KanjoTestCase
{
    private const string Home = "/Users/me";

    private static Project NewProject(string id, string? remote = null, string[]? paths = null,
        bool missing = true, int days = 1) =>
        new(id, id, remote, paths ?? [id], missing, 1, new Tokens(1, 0, 0, 0, 0, 1), 1, "2026-12-01", "2026-12-01",
            RoList<AgentCost>.Empty, RoList<ModelCost>.Empty,
            Enumerable.Range(1, days).Select(d => new DayCost($"2026-12-{d:00}", 1, 1, null, null)).ToList(),
            RoList<BranchCost>.Empty, RoList<Session>.Empty);

    private static void AssertIds(IEnumerable<string> expected, IEnumerable<Project> projects, params string[] pinned) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal),
            TemporaryProjects.Ids(projects, pinned, Home).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("pipishrimp-relay-1798173001-13179-0", "pipishrimp-relay-#")]
    [InlineData("job_a1b2c3d4", "job-#")]
    [InlineData("550e8400-e29b-41d4-a716-446655440000", "#")]
    [InlineData("kanjo", null)]
    [InlineData("app-2", null)]
    [InlineData("site-2026", null)]
    [InlineData("k12-teaching", null)]
    [InlineData("reussir-en-francais", null)]
    [InlineData("web3", null)]
    public void NameTemplates(string name, string? expected) =>
        Assert.Equal(expected, TemporaryProjects.NameTemplate(name));

    [Fact]
    public void BatchesOfAnyToolAreTemporary()
    {
        var relay = new[] { "1798173001-13179-0", "1798173073-16695-0", "1798173084-18559-0" }
            .Select(n => "/Users/me/relay-worktrees-x/relay-" + n).ToList();
        var other = new[] { "a1b2c3d4", "9f8e7d6c", "0011aabb" }
            .Select(n => @"C:\Users\me\sandboxes\job_" + n).ToList();
        AssertIds(relay.Concat(other), relay.Concat(other).Select(id => NewProject(id)));
        // 会话的工作目录在一次性目录的子目录里也算。
        var nested = relay.Select(p => p + "/books-out").ToList();
        AssertIds(nested, nested.Select(id => NewProject(id)));
        // 同一批里还没清掉的那个跟着一起收。
        AssertIds(relay, [NewProject(relay[0], missing: false), NewProject(relay[1]), NewProject(relay[2])]);
    }

    [Fact]
    public void MissingFoldersInsideWorktreeOrScratchFolders()
    {
        const string gone = "/Users/me/orca/worktrees/mako";
        AssertIds([gone], [NewProject(gone)]);
        AssertIds([], [NewProject(gone, missing: false)]);
    }

    [Fact]
    public void RealProjectsStay()
    {
        AssertIds([], new[] { "app", "site", "notes", "app-2", "app-3" }.Select(n => NewProject("/Users/me/code/" + n)));
        AssertIds([], new[] { "20261201", "20261202", "20261203" }
            .Select(n => NewProject("/Users/me/log/" + n, missing: false)));
        var runs = new[] { "111111", "222222", "333333" }.Select(n => "/Users/me/x/run-" + n).ToList();
        AssertIds([], runs.Take(2).Select(id => NewProject(id)));
        AssertIds([], runs.Select(id => NewProject(id, days: 4)));
        AssertIds([], runs.Select(id =>
            NewProject("github.com/me/" + id[^6..], remote: "github.com/me/app", paths: [id])));
        // 用户目录名带编号时，下面的项目不能被当成一批。
        AssertIds([], new[] { "a", "b", "c" }.Select(n => NewProject("/Users/me123456/code/" + n)));
    }

    [Fact]
    public void PinnedStaysInTheProjectList()
    {
        var runs = new[] { "111111", "222222", "333333" }.Select(n => "/Users/me/x/run-" + n).ToList();
        AssertIds(runs.Skip(1), runs.Select(id => NewProject(id)), runs[0]);
    }

    /// <summary>总览把一次性目录收成一行；展开后只创建看得见的行，置顶一个就回到项目列表。</summary>
    [Fact]
    public void TheOverviewCollectsThemInOneLine()
    {
        OnUi(() =>
        {
            const int count = 2000;
            var runs = Enumerable.Range(0, count).Select(i => NewProject($"/Users/me/x/run-{100000 + i}")).ToList();
            var fixture = LoadFixture();
            var report = fixture with { Projects = fixture.Projects.Concat(runs).ToList() };
            var settings = AppSettings.InMemory();
            settings.Set(SettingsKeys.AppLanguage, "en");
            settings.Set(SettingsKeys.SourceKind, "cli");
            L10n.Store = settings;
            L10n.ResetCache();
            var services = new AppServices(settings, ["--snapshot"], TempDir(), new FakeBackgroundScheduler(),
                new FakeLogWatcherFactory(), new FakePowerMonitor(), loadCliReport: _ => report);
            services.LoadQuietly();
            var panel = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            Dispatcher.UIThread.RunJobs();
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);
            IEnumerable<string?> Names() => page.GetVisualDescendants().OfType<MiddleTruncatedText>()
                .Select(t => t.Text).Where(t => t!.Contains("/run-", StringComparison.Ordinal));

            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == L10n.TrL(null, "overview.temporary_footer", count, Fmt.Money(count, report.Currency)));
            Assert.Empty(Names());

            var show = page.GetVisualDescendants().OfType<Clickable>()
                .First(c => (c.Child as TextBlock)?.Text == L10n.Tr("common.show"));
            show.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            page.Offset = new Avalonia.Vector(0, 2000);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.InRange(Names().Count(), 1, 200);
            window.Close();
        });
    }
}
