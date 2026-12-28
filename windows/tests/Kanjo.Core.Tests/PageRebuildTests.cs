using System.Globalization;
using System.Reflection;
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
/// 面板不该因为磁盘扫描、家庭上报或发布进度把整页拆掉重建。
/// 那些事件只改页脚或设置页自己的状态；整页重建会丢掉磁盘页的选中和设置页的滚动位置。
/// 用各页的 <c>ConstructionCount</c> 计数，而不是看界面长得像不像。
/// </summary>
public sealed class PageRebuildTests : KanjoTestCase
{
    /// <summary>
    /// <c>--snapshot</c> 让设置页不要去跑 CLI 预热档位表。面板本身不是截图模式，页面实例还在。
    /// </summary>
    private static AppServices NewServices(string? diskPath = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var args = new List<string> { "--snapshot", "--data", FixturePath };
        if (diskPath is not null)
        {
            args.Add("--disk-data");
            args.Add(diskPath);
        }
        return new AppServices(settings, args.ToArray(), TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor());
    }

    /// <summary>磁盘样本的时间改成现在，打开磁盘页时不会因为过期再扫一次。</summary>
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

    private static PanelView Show(AppServices services, AppRoute route)
    {
        var panel = new PanelView(services, route);
        TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
        Dispatcher.UIThread.RunJobs();
        return panel;
    }

    [Fact]
    public void TestFamilyAndPublishActivityDoesNotRebuildOverview()
    {
        OnUi(() =>
        {
            var services = NewServices();
            services.LoadQuietly();
            var panel = Show(services, AppRoute.Overview);
            var page = panel.CurrentPage;
            var count = OverviewPage.ConstructionCount;

            services.Family.Activity.Notify();
            services.Publish.Activity.Notify();
            Dispatcher.UIThread.RunJobs();

            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, OverviewPage.ConstructionCount);
        });
    }

    [Fact]
    public void TestDiskRefreshDoesNotReplaceDiskPage()
    {
        OnUi(() =>
        {
            var services = NewServices(FreshDiskFile());
            services.Disk.RefreshBlocking();
            var panel = Show(services, AppRoute.Disk);
            var page = panel.CurrentPage as DiskPage;
            Assert.NotNull(page);
            var count = DiskPage.ConstructionCount;

            services.Disk.RefreshBlocking();
            Dispatcher.UIThread.RunJobs();

            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, DiskPage.ConstructionCount);
        });
    }

    [Fact]
    public void TestFamilyActivityDoesNotReplaceSettingsPage()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var panel = Show(services, AppRoute.Settings);
            var page = panel.CurrentPage;
            Assert.IsType<SettingsPage>(page);
            var count = SettingsPage.ConstructionCount;

            services.Family.Activity.Notify();
            Dispatcher.UIThread.RunJobs();

            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, SettingsPage.ConstructionCount);
        });
    }

    /// <summary>用量刷新（AppServices.Changed）不该换掉磁盘页：选中项 / 预览 / 清理结果都在页面实例上。</summary>
    [Fact]
    public void TestUsageRefreshKeepsDiskPageAndSelection()
    {
        OnUi(() =>
        {
            var services = NewServices(FreshDiskFile());
            services.LoadQuietly();
            services.Disk.RefreshBlocking();
            var panel = Show(services, AppRoute.Disk with { Anchor = RouteAnchors.DiskExpanded });
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            // 条目的勾选框没有文字（带文字的是「自动清理已合并的工作树」开关）。
            var box = page.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsEnabled && c.Content is null);
            box.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            var selected = page.Selected.ToList();
            Assert.NotEmpty(selected);
            var count = DiskPage.ConstructionCount;

            services.NotifyChanged();
            Dispatcher.UIThread.RunJobs();

            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, DiskPage.ConstructionCount);
            Assert.Equal(selected, page.Selected.ToList());
        });
    }

    /// <summary>设置页里切一个开关 / 后台刷新：原地重建，不换新页面，滚动位置保留。</summary>
    [Fact]
    public void TestUsageRefreshKeepsSettingsPageAndScroll()
    {
        OnUi(() =>
        {
            var services = NewServices();
            services.LoadQuietly();
            var panel = Show(services, AppRoute.Settings with { Anchor = SettingsTab.Data.Anchor() });
            var page = Assert.IsType<SettingsPage>(panel.CurrentPage);
            page.UpdateLayout();
            page.Scroller.ScrollTo(100);
            Dispatcher.UIThread.RunJobs();
            var offset = page.Scroller.VerticalOffset;
            Assert.True(offset > 0);
            var count = SettingsPage.ConstructionCount;

            services.NotifyChanged();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, SettingsPage.ConstructionCount);
            Assert.Equal(offset, page.Scroller.VerticalOffset, 1);
        });
    }

    /// <summary>总览因为数据刷新重建时，新页面要回到原来的滚动位置（不是每次刷新跳回顶部）。</summary>
    [Fact]
    public void TestUsageRefreshKeepsOverviewScroll()
    {
        OnUi(() =>
        {
            var services = NewServices();
            services.LoadQuietly();
            var panel = Show(services, AppRoute.Overview);
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);
            page.UpdateLayout();
            page.ScrollTo(200);
            Dispatcher.UIThread.RunJobs();
            var offset = page.VerticalOffset;
            Assert.True(offset > 0);

            services.NotifyChanged();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var rebuilt = Assert.IsType<OverviewPage>(panel.CurrentPage);
            Assert.Equal(offset, rebuilt.VerticalOffset, 1);
        });
    }

    [Fact]
    public void TestClosedPanelDoesNotRebuild()
    {
        OnUi(() =>
        {
            var services = NewServices();
            services.LoadQuietly();
            var panel = Show(services, AppRoute.Overview);
            var window = TopLevel.GetTopLevel(panel) as Window;
            Assert.NotNull(window);

            window!.Content = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
            var count = OverviewPage.ConstructionCount;

            services.NotifyChanged();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(count, OverviewPage.ConstructionCount);
        });
    }

    [Fact]
    public void TestFooterRefreshNotifiesTwice()
    {
        OnUi(() =>
        {
            var services = NewServices(FreshDiskFile());
            services.LoadQuietly();
            var panel = Show(services, AppRoute.Overview);
            var button = panel.GetVisualDescendants().OfType<Clickable>()
                .First(c => ToolTip.GetTip(c) as string == "Refresh now");
            var click = button.Press!;

            var seen = 0;
            var last = DateTime.UtcNow;
            var gate = new object();
            services.Changed += () =>
            {
                lock (gate)
                {
                    seen++;
                    last = DateTime.UtcNow;
                }
            };

            var before = OverviewPage.ConstructionCount;
            var page = panel.CurrentPage;
            click();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                int n;
                DateTime stamp;
                lock (gate)
                {
                    n = seen;
                    stamp = last;
                }
                if (n >= 2 && !services.IsLoading && DateTime.UtcNow - stamp >= TimeSpan.FromMilliseconds(80))
                    break;
                Thread.Sleep(20);
            }
            Dispatcher.UIThread.RunJobs();

            int total;
            lock (gate) total = seen;
            // 一次刷新开始、结束各通知一次。按钮自己不再多通知一次。
            Assert.Equal(2, total);
            // 两次通知都在原页面上重画：展开状态、排序和滚动位置不丢（Mac 的 @State）。
            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(before, OverviewPage.ConstructionCount);
        });
    }

    private static Clickable FindClickableText(Control root, string text) =>
        root.GetVisualDescendants().OfType<Clickable>()
            .First(c => c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text));

    private static void Activate(Clickable clickable) =>
        clickable.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Enter,
        });

    /// <summary>总览页本地展开 / 收起开关应原地重建内容，保持切换后的状态而不重新构造页面。</summary>
    [Fact]
    public void TestOverviewExpandCollapseTogglesStayToggled()
    {
        OnUi(() =>
        {
            var services = NewServices();
            services.LoadQuietly();
            var hiddenId = services.Report!.Projects[^1].Id;
            services.Settings.Set(SettingsKeys.HiddenProjects, ProjectPrefs.Toggle(hiddenId, ""));

            var panel = Show(services, AppRoute.Overview);
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);
            var count = OverviewPage.ConstructionCount;

            // 隐藏项目展开 / 收起。
            Activate(FindClickableText(page, L10n.Tr("common.show")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, OverviewPage.ConstructionCount);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == L10n.Tr("common.hide"));

            Activate(FindClickableText(page, L10n.Tr("common.hide")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == L10n.Tr("common.show"));

            // 模型列表「+N more」展开 / 收起。
            var ctx = new RangeContext(services.Report!, services.Settings.GetString(SettingsKeys.TimeRange), services.Now);
            var totalModels = ModelAggregation.Aggregate(ctx.Filtered()).Count;
            Assert.True(totalModels > 8, "sample fixture should have more than 8 models");
            var moreLabel = L10n.TrL(null, "overview.models.more", totalModels - 8);

            Activate(FindClickableText(page, moreLabel));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, OverviewPage.ConstructionCount);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == L10n.Tr("common.show_fewer"));

            Activate(FindClickableText(page, L10n.Tr("common.show_fewer")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == moreLabel);
        });
    }

    private static readonly string[] TemporaryRuns = ["run-111111", "run-222222", "run-333333"];

    /// <summary>
    /// 在样本报告上加三个机器编号、全部缺失的临时目录（每个 <paramref name="cost"/> 美元，没有用量天数），范围开到 All。
    /// </summary>
    private static AppServices ServicesWithTemporaryRuns(IReadOnlyList<string>? names = null, double cost = 2.5)
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FixturePath))!;
        var projects = json["projects"]!.AsArray();
        var template = projects[0]!.AsObject().ToJsonString();
        foreach (var name in names ?? TemporaryRuns)
        {
            var copy = System.Text.Json.Nodes.JsonNode.Parse(template)!.AsObject();
            var path = @"C:\Users\me\x\" + name;
            copy["id"] = path;
            copy["name"] = name;
            copy["remote"] = null;
            copy["paths"] = new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(path));
            copy["path_missing"] = true;
            copy["cost"] = cost;
            copy["by_day"] = new System.Text.Json.Nodes.JsonArray();
            projects.Add(copy);
        }
        return ServicesFor(json, "all");
    }

    /// <summary>把改过的报告写成文件，用它开一份快照服务，时间范围用 <paramref name="range"/>。</summary>
    private static AppServices ServicesFor(System.Text.Json.Nodes.JsonNode json, string range)
    {
        var path = Path.Combine(TempDir(), "report-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json.ToJsonString());

        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        settings.Set(SettingsKeys.TimeRange, range);
        L10n.Store = settings;
        L10n.ResetCache();
        return new AppServices(settings, ["--snapshot", "--data", path], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor());
    }

    /// <summary>页面上画出来的文字，按视觉树顺序；中部省略的文字取它的完整 Text。</summary>
    private static List<string> TextsOf(Control root) =>
        root.GetVisualDescendants()
            .Select(v => v switch
            {
                TextBlock t => t.Text ?? string.Empty,
                MiddleTruncatedText m => m.Text,
                _ => null,
            })
            .OfType<string>()
            .ToList();

    /// <summary>项目名所在的那一行里、带指定提示的按钮（置顶 / 取消置顶）。</summary>
    private static Clickable ButtonBeside(Control page, string name, string tip)
    {
        var label = page.GetVisualDescendants()
            .First(v => v is TextBlock t ? t.Text == name : v is MiddleTruncatedText m && m.Text == name);
        foreach (var ancestor in label.GetVisualAncestors())
        {
            var button = ancestor.GetVisualDescendants().OfType<Clickable>()
                .FirstOrDefault(c => ToolTip.GetTip(c) as string == tip);
            if (button is not null) return button;
        }
        throw new InvalidOperationException($"no '{tip}' button beside {name}");
    }

    /// <summary>
    /// 临时目录（Mac <c>TemporaryProjects</c>）：不进项目列表，底下一行「Temporary: N folders · $X · Show」；
    /// 收起时不建行，展开后列出；置顶其中一个后回到列表，临时分组只剩其余的。
    /// </summary>
    [Fact]
    public void TestTemporaryProjectsCollapseIntoFooterAndPinBringsOneBack()
    {
        OnUi(() =>
        {
            var services = ServicesWithTemporaryRuns();
            services.LoadQuietly();
            var currency = services.Report!.Currency;
            string Footer(int count) =>
                L10n.TrL(null, "overview.temporary_footer", count, Fmt.Money(2.5 * count, currency));

            var panel = Show(services, AppRoute.Overview);
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);
            var count = OverviewPage.ConstructionCount;
            List<string> Texts() => TextsOf(page);

            // 收起：只有折叠行，三个临时目录的名字都不在页面上。
            Assert.Contains(Footer(3), Texts());
            foreach (var name in TemporaryRuns) Assert.DoesNotContain(name, Texts());

            // 展开：三行都出现，原地重建，页面实例不变。
            Activate(FindClickableText(page, L10n.Tr("common.show")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(count, OverviewPage.ConstructionCount);
            foreach (var name in TemporaryRuns) Assert.Contains(name, Texts());
            Assert.Contains(L10n.Tr("common.hide"), Texts());

            // 置顶第一个：它回到项目列表（在折叠行之前，按钮变成取消置顶），折叠行剩两个。
            Activate(ButtonBeside(page, TemporaryRuns[0], L10n.Tr("overview.action.pin")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            var texts = Texts();
            Assert.Contains(Footer(2), texts);
            Assert.True(texts.IndexOf(TemporaryRuns[0]) < texts.IndexOf(Footer(2)));
            Assert.Equal(L10n.Tr("overview.action.unpin"),
                ToolTip.GetTip(ButtonBeside(page, TemporaryRuns[0], L10n.Tr("overview.action.unpin"))) as string);
        });
    }

    /// <summary>几千个临时目录：展开后只创建看得见的行，滚到列表末尾能看到最后一个。</summary>
    [Fact]
    public void TestThousandsOfTemporaryProjectsOnlyBuildTheRowsInView()
    {
        OnUi(() =>
        {
            var names = Enumerable.Range(0, 2000).Select(i => $"run-{100000 + i}").ToList();
            var services = ServicesWithTemporaryRuns(names);
            services.LoadQuietly();
            var panel = Show(services, AppRoute.Overview);
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);
            List<string> Rows() => TextsOf(page).Where(names.Contains).ToList();
            void Settle()
            {
                for (var i = 0; i < 4; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    panel.UpdateLayout();
                }
            }

            Assert.Empty(Rows());
            Activate(FindClickableText(page, L10n.Tr("common.show")));
            Settle();
            // 所有行的高度都算进了滚动区域，但没有都建出来。
            Assert.True(page.Extent.Height > 2000 * 15, $"extent {page.Extent.Height}");
            Assert.InRange(Rows().Count, 0, 200);

            // 列表下面还有别的卡片：滚到列表的末尾，不是页面的末尾。
            var list = page.GetVisualDescendants().OfType<VirtualizingStackPanel>().Single();
            for (var i = 0; i < 2; i++)
            {
                var end = list.TranslatePoint(new Point(0, list.Bounds.Height), page)!.Value.Y;
                page.Offset += new Vector(0, end - page.Viewport.Height);
                Settle();
            }
            Assert.Contains(names[^1], Rows());
            Assert.InRange(Rows().Count, 1, 200);
        });
    }

    /// <summary>临时分组在隐藏分组的上面；隐藏的临时目录不进临时分组，而是进隐藏分组。</summary>
    [Fact]
    public void TestTemporaryFooterSitsAboveHiddenFooterAndHiddenTemporaryMovesThere()
    {
        OnUi(() =>
        {
            var services = ServicesWithTemporaryRuns();
            services.LoadQuietly();
            var report = services.Report!;
            var currency = report.Currency;
            var hiddenId = report.Projects[1].Id;
            var hiddenCost = report.Projects.First(p => p.Id == hiddenId).Cost;
            services.Settings.Set(SettingsKeys.HiddenProjects,
                ProjectPrefs.Serialize([hiddenId, @"C:\Users\me\x\" + TemporaryRuns[1]]));

            var panel = Show(services, AppRoute.Overview);
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);

            var temporary = L10n.TrL(null, "overview.temporary_footer", 2, Fmt.Money(5.0, currency));
            var hidden = L10n.TrL(null, "overview.hidden_footer", 2, Fmt.Money(hiddenCost + 2.5, currency));
            var texts = TextsOf(page);
            Assert.Contains(temporary, texts);
            Assert.Contains(hidden, texts);
            Assert.True(texts.IndexOf(temporary) < texts.IndexOf(hidden));
            Assert.DoesNotContain(TemporaryRuns[1], texts);
        });
    }

    /// <summary>
    /// 闲置行只数列表里没有用量的项目：临时目录不计入（Mac <c>arrange</c> 里 idle = listed − shown）。
    /// 1 个普通项目 + 3 个临时目录都在 7 天内没有用量，应该写「1 project」，不是「4 projects」。
    /// </summary>
    [Fact]
    public void TestIdleLineDoesNotCountTemporaryProjects()
    {
        OnUi(() =>
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FixturePath))!;
            var template = json["projects"]!.AsArray()[0]!.AsObject().ToJsonString();
            var projects = new System.Text.Json.Nodes.JsonArray();
            projects.Add(IdleProject(template, "/Users/me/code/notes", "notes", missing: false));
            foreach (var name in TemporaryRuns)
            {
                projects.Add(IdleProject(template, @"C:\Users\me\x\" + name, name, missing: true));
            }
            json["projects"] = projects;

            var services = ServicesFor(json, "days7");
            services.LoadQuietly();
            var panel = Show(services, AppRoute.Overview);
            var page = Assert.IsType<OverviewPage>(panel.CurrentPage);

            var texts = TextsOf(page);
            Assert.Contains(L10n.TrL(null, "overview.projects.idle.singular", 1), texts);
            Assert.DoesNotContain(L10n.TrL(null, "overview.projects.idle.plural", 4), texts);
        });
    }

    /// <summary>没有用量的项目：花费、token、会话、credits 都清零，时间范围内什么都没有。</summary>
    private static System.Text.Json.Nodes.JsonNode IdleProject(string template, string id, string name, bool missing)
    {
        var copy = System.Text.Json.Nodes.JsonNode.Parse(template)!.AsObject();
        copy["id"] = id;
        copy["name"] = name;
        copy["remote"] = null;
        copy["paths"] = new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(id));
        copy["path_missing"] = missing;
        copy["cost"] = 0;
        copy["credits"] = 0;
        copy["sessions"] = 0;
        copy["tokens"] = System.Text.Json.Nodes.JsonNode.Parse(
            """{"input":0,"output":0,"cache_read":0,"cache_write":0,"thinking":0,"total":0}""");
        copy["by_day"] = new System.Text.Json.Nodes.JsonArray();
        copy["by_agent"] = new System.Text.Json.Nodes.JsonArray();
        copy["by_model"] = new System.Text.Json.Nodes.JsonArray();
        copy["sessions_detail"] = new System.Text.Json.Nodes.JsonArray();
        return copy;
    }

    /// <summary>
    /// 分享图（Mac <c>ShareImage.copy</c>）不列临时目录，总额不变。<c>CopyUsageImage</c> 直接写剪贴板，没有可测的缝，
    /// 所以这里用同样的方式组出 unlisted（隐藏 ∪ 临时目录）去调 <see cref="ShareSummary.Build"/>。
    /// </summary>
    [Fact]
    public void TestShareSummaryLeavesTemporaryProjectsOutButKeepsTotals()
    {
        OnUi(() =>
        {
            var services = ServicesWithTemporaryRuns();
            services.LoadQuietly();
            var report = services.Report!;
            var temporaryPaths = TemporaryRuns.Select(name => @"C:\Users\me\x\" + name).ToList();

            var unlisted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            unlisted.UnionWith(TemporaryProjects.Ids(report.Projects, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
            var baseline = ShareSummary.Build(report, "all", null, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            var summary = ShareSummary.Build(report, "all", null, unlisted);

            // 没排除之前三个临时目录都在马赛克里；排除之后一个都不在，总额、币种不变。
            var baselineIds = baseline.MosaicProjects.Select(p => p.Id).ToList();
            foreach (var path in temporaryPaths) Assert.Contains(path, baselineIds);
            var listedIds = summary.MosaicProjects.Select(p => p.Id).ToList();
            foreach (var path in temporaryPaths) Assert.DoesNotContain(path, listedIds);
            Assert.Equal(baseline.Totals, summary.Totals);
            Assert.Equal(baseline.Currency, summary.Currency);
        });
    }

    /// <summary>欢迎窗口（Mac <c>WelcomeView</c>）的拼图也不画临时目录，总额照算。</summary>
    [Fact]
    public void TestWelcomeMosaicLeavesTemporaryProjectsOut()
    {
        OnUi(() =>
        {
            var services = ServicesWithTemporaryRuns(cost: 100); // 色块够大才写名字
            services.LoadQuietly();
            var report = services.Report!;
            var everything = new MosaicView(report.Projects.OrderByDescending(p => p.Cost).ToList(), 340, report.Currency);
            Assert.Contains(TextsOf(everything), TemporaryRuns.Contains);

            var texts = TextsOf(TestWindows.ShowSizedToContent(new WelcomeView(services, () => { })));
            Assert.Contains(Fmt.Money(report.Totals.Cost, report.Currency), texts);
            Assert.DoesNotContain(texts, TemporaryRuns.Contains);
        });
    }

    /// <summary>项目详情页的模型列表、Locations 和临时路径展开 / 收起应原地生效且真正按折叠上限截断。</summary>
    [Fact]
    public void TestProjectDetailExpandCollapseTogglesStayToggled()
    {
        OnUi(() =>
        {
            var services = NewServices();
            services.LoadQuietly();
            var project = services.Report!.Projects.First(p => p.ByModel.Count > 8 && p.Paths.Count > 1);
            var index = services.Report.Projects.OrderByDescending(p => p.Cost).ToList().FindIndex(p => p.Id == project.Id);

            var panel = Show(services, AppRoute.Project(project.Id, index));
            var page = Assert.IsType<ProjectDetailPage>(panel.CurrentPage);

            Grid ModelsGrid() => (Grid)page.GetVisualDescendants().OfType<TextBlock>()
                .First(t => t.Text == L10n.Tr("project.model"))
                .GetVisualParent()!;

            // 模型表默认折叠到 8 行（+1 表头行），展开后显示全部行。
            Assert.Equal(9, ModelsGrid().RowDefinitions.Count);
            var showAllModels = L10n.TrL(null, "common.show_all", project.ByModel.Count, L10n.Tr("project.noun.models"));
            Activate(FindClickableText(page, showAllModels));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(1 + project.ByModel.Count, ModelsGrid().RowDefinitions.Count);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == L10n.Tr("common.show_fewer"));

            Activate(FindClickableText(page, L10n.Tr("common.show_fewer")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Equal(9, ModelsGrid().RowDefinitions.Count);

            // Locations 与临时工作树路径展开 / 收起。
            Assert.False(page.LocationsOpen);
            Activate(FindClickableText(page, L10n.Tr("common.show")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.True(page.LocationsOpen);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == L10n.Tr("common.hide"));

            var split = PathKinds.SplitPaths(project.Paths.ToList());
            Assert.NotEmpty(split.Temporary);
            var tempShow = split.Temporary.Count == 1
                ? L10n.TrL(null, "project.locations.temporary.singular", split.Temporary.Count)
                : L10n.TrL(null, "project.locations.temporary.plural", split.Temporary.Count);
            var tempHide = split.Temporary.Count == 1
                ? L10n.TrL(null, "project.locations.hide_temp.singular", split.Temporary.Count)
                : L10n.TrL(null, "project.locations.hide_temp.plural", split.Temporary.Count);

            Activate(FindClickableText(page, tempShow));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(page, panel.CurrentPage);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == tempHide);
        });
    }

    /// <summary>
    /// 切换 PanelViewMode（Projects ↔ Agents）能渲染 AgentsPage、展示 agent 行与 credits、
    /// 支持原地展开详情并干净切回 OverviewPage。
    /// </summary>
    [Fact]
    public void TestPanelViewModeSwitchesBetweenProjectsAndAgentsWithCredits()
    {
        OnUi(() =>
        {
            // 在测试报告中注入带 credits 的 agent，验证 AgentsPage 同时展示普通 agent 与 credits。
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FixturePath))!;
            json["totals"]!["credits"] = 42.5;
            var projects = json["projects"]!.AsArray();
            var p0 = projects[0]!.AsObject();
            p0["credits"] = 42.5;
            p0["by_agent"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse(
                """{"agent":"qoder_ide","label":"Qoder IDE","cost":0,"credits":42.5,"tokens":{"input":1000,"output":500,"cache_read":500,"cache_write":0,"thinking":0,"total":2000},"sessions":1}"""));
            p0["by_model"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse(
                """{"model":"qoder-pro","agent":"qoder_ide","cost":0,"credits":42.5,"tokens":{"input":1000,"output":500,"cache_read":500,"cache_write":0,"thinking":0,"total":2000},"estimated":false}"""));
            var creditPath = Path.Combine(TempDir(), "report-credits.json");
            File.WriteAllText(creditPath, json.ToJsonString());

            var settings = AppSettings.InMemory();
            settings.Set(SettingsKeys.AppLanguage, "en");
            L10n.Store = settings;
            L10n.ResetCache();
            var services = new AppServices(settings, ["--snapshot", "--data", creditPath], TempDir(),
                new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor());
            services.LoadQuietly();

            // 默认保持 Projects → OverviewPage
            var panel = Show(services, AppRoute.Overview);
            Assert.Equal(PanelViewMode.Projects, services.PanelViewMode);
            Assert.IsType<OverviewPage>(panel.CurrentPage);

            // 通过 PanelModeHeader 点击切换到 Agents
            Activate(FindClickableText(panel, L10n.Tr("view_mode.agents")));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();

            Assert.Equal(PanelViewMode.Agents, services.PanelViewMode);
            var agentsPage = Assert.IsType<AgentsPage>(panel.CurrentPage);
            var texts = agentsPage.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("Claude Code", texts);
            Assert.Contains("Qoder IDE", texts);
            Assert.Contains(L10n.TrL(null, "overview.credits_count", Fmt.Credits(42.5)), texts);

            // 点击某一行把详情卡钉在面板旁边（不重新构造 AgentsPage，页面里不内联展开）
            var agentsCount = AgentsPage.ConstructionCount;
            var agyLabel = services.Report!.AgentLabels()["antigravity"];
            Activate(FindClickableText(agentsPage, agyLabel));
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Same(agentsPage, panel.CurrentPage);
            Assert.Equal(agentsCount, AgentsPage.ConstructionCount);
            Assert.Equal("antigravity", agentsPage.ExpandedAgent);
            var cardTexts = panel.Hover.SideCardContent!.GetVisualDescendants().OfType<TextBlock>()
                .Select(t => t.Text).ToList();
            Assert.Contains(L10n.Tr("agents.detail.by_account").ToUpperInvariant(), cardTexts);
            Assert.Contains(L10n.Tr("agents.detail.models").ToUpperInvariant(), cardTexts);
            Assert.Contains(L10n.Tr("agents.detail.where_money_went").ToUpperInvariant(), cardTexts);

            // 切回 Projects → OverviewPage
            services.SetPanelViewMode(PanelViewMode.Projects);
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Assert.Equal(PanelViewMode.Projects, services.PanelViewMode);
            Assert.IsType<OverviewPage>(panel.CurrentPage);
        });
    }

    private sealed class SwitchableDiskSource : IDiskSource
    {
        public Func<DiskReport> LoadFunc { get; set; } = () => throw new InvalidOperationException("not configured");

        public DiskReport Load() => LoadFunc();

        public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed,
            IReadOnlyList<string>? onlyPaths = null) => throw new NotSupportedException();
    }

    private static AppServices NewLiveServices(IDiskSource? diskSource = null)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        return new AppServices(settings, ["--data", FixturePath], TempDir(),
            new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
            familyTokens: new InMemoryFamilyTokenStorage(),
            diskSource: diskSource,
            loadCliReport: _ => throw new InvalidOperationException("CLI must not run in test"));
    }

    private static DiskReport FreshDiskReport()
    {
        var root = DefaultPaths.RepoRoot ?? throw new InvalidOperationException("repo root unavailable");
        var text = File.ReadAllText(Path.Combine(root, "ui", "fixtures", "disk-sample.json"));
        var stamped = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        text = text.Replace("\"generated_at\": \"2026-10-25T10:00:00Z\"",
            "\"generated_at\": \"" + stamped + "\"", StringComparison.Ordinal);
        return DiskDecoder.Decode(System.Text.Encoding.UTF8.GetBytes(text));
    }

    private static string FooterStatusText(PanelView panel)
    {
        var refreshButton = panel.GetVisualDescendants().OfType<Clickable>()
            .First(c => ToolTip.GetTip(c) as string == L10n.Tr("menu.refresh_now"));
        var left = Assert.IsAssignableFrom<Panel>(refreshButton.GetVisualParent());
        return left.Children.OfType<TextBlock>().Single().Text ?? "";
    }

    [Fact]
    public void TestFooterShowsLastRefreshTimeOutsideSnapshotMode()
    {
        OnUi(() =>
        {
            var overviewRefresh = new DateTimeOffset(2026, 6, 15, 8, 10, 0, TimeSpan.Zero);
            var diskRefresh = new DateTimeOffset(2026, 6, 15, 9, 25, 0, TimeSpan.Zero);
            var now = diskRefresh.AddMinutes(90);

            var expectedOverview = L10n.TrL(null, "menu.updated_at", ShortDate.Clock(overviewRefresh));
            var expectedDisk = L10n.TrL(null, "menu.updated_at", ShortDate.Clock(diskRefresh));
            var currentClock = ShortDate.Clock(now);
            Assert.NotEqual(expectedOverview, expectedDisk);
            Assert.DoesNotContain(currentClock, expectedOverview);
            Assert.DoesNotContain(currentClock, expectedDisk);

            var diskSource = new SwitchableDiskSource { LoadFunc = FreshDiskReport };
            var services = NewLiveServices(diskSource);
            services.Clock = () => overviewRefresh;
            services.Disk.Clock = () => diskRefresh;

            services.LoadQuietly();
            services.Disk.RefreshBlocking();
            services.Clock = () => now;
            services.Disk.Clock = () => now;

            Assert.False(services.SnapshotMode);
            Assert.Equal(overviewRefresh, services.LastRefresh);
            Assert.Equal(diskRefresh, services.Disk.LastRefresh);

            var panel = Show(services, AppRoute.Overview);
            var overviewFooter = FooterStatusText(panel);
            Assert.Equal(expectedOverview, overviewFooter);
            Assert.DoesNotContain(currentClock, overviewFooter);

            panel.Navigate(AppRoute.Disk);
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();

            var diskFooter = FooterStatusText(panel);
            Assert.Equal(expectedDisk, diskFooter);
            Assert.DoesNotContain(currentClock, diskFooter);
            Assert.NotEqual(expectedOverview, diskFooter);
        });
    }

    [Fact]
    public void TestDiskErrorBannerShownOverReportAndClearedOnSuccess()
    {
        OnUi(() =>
        {
            var report = FreshDiskReport();
            var diskSource = new SwitchableDiskSource { LoadFunc = () => report };
            var services = NewLiveServices(diskSource);
            services.Disk.RefreshBlocking();

            var panel = Show(services, AppRoute.Disk);
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            var bannerTitle = L10n.Tr("menu.refresh_failed_banner");

            var initialTexts = page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(L10n.Tr("disk.by_agent").ToUpperInvariant(), initialTexts);
            Assert.DoesNotContain(bannerTitle, initialTexts);

            diskSource.LoadFunc = () => throw new InvalidOperationException("disk scan timed out");
            services.Disk.RefreshBlocking();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();

            Assert.Same(page, panel.CurrentPage);
            Assert.NotNull(services.Disk.Report);
            Assert.Equal("disk scan timed out", services.Disk.Error);
            var failedTexts = page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(L10n.Tr("disk.by_agent").ToUpperInvariant(), failedTexts);
            Assert.Contains(bannerTitle, failedTexts);
            Assert.Contains("disk scan timed out", failedTexts);

            diskSource.LoadFunc = () => report;
            services.Disk.RefreshBlocking();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();

            Assert.Same(page, panel.CurrentPage);
            Assert.Null(services.Disk.Error);
            var recoveredTexts = page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(L10n.Tr("disk.by_agent").ToUpperInvariant(), recoveredTexts);
            Assert.DoesNotContain(bannerTitle, recoveredTexts);
            Assert.DoesNotContain("disk scan timed out", recoveredTexts);
        });
    }

    private static (double Top, double Bottom) VerticalSpan(Control control, Control ancestor)
    {
        var origin = control.TranslatePoint(default, ancestor);
        Assert.NotNull(origin);
        return (origin!.Value.Y, origin.Value.Y + control.Bounds.Height);
    }

    private static TextBlock DiskFooter(DiskPage page, DiskReport report)
    {
        var footerText = L10n.TrL(null, "overview.generated_footer",
            Fmt.Timestamp(report.GeneratedAt), report.SchemaVersion);
        return page.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Text == footerText);
    }

    [Fact]
    public void TestDiskPageScrollsAtPanelSizeAndFooterReachable()
    {
        OnUi(() =>
        {
            var report = FreshDiskReport();
            var diskSource = new SwitchableDiskSource { LoadFunc = () => report };
            var services = NewLiveServices(diskSource);
            services.Disk.RefreshBlocking();

            var panel = Show(services, AppRoute.Disk);
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var scroll = page.GetVisualDescendants().OfType<ScrollPage>().Single();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height,
                $"extent={scroll.Extent.Height} viewport={scroll.Viewport.Height}");
            var scrollSpan = VerticalSpan(scroll, page);
            Assert.True(scrollSpan.Bottom <= page.Bounds.Height + 0.5,
                $"scrollBottom={scrollSpan.Bottom} pageHeight={page.Bounds.Height}");

            scroll.ScrollTo(double.MaxValue);
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.True(scroll.VerticalOffset > 0);
            var footerSpan = VerticalSpan(DiskFooter(page, report), page);
            Assert.True(footerSpan.Top >= scrollSpan.Top - 0.5 && footerSpan.Bottom <= scrollSpan.Bottom + 0.5,
                $"footer=[{footerSpan.Top},{footerSpan.Bottom}] scroll=[{scrollSpan.Top},{scrollSpan.Bottom}]");
            Assert.True(footerSpan.Bottom <= page.Bounds.Height + 0.5,
                $"footerBottom={footerSpan.Bottom} pageHeight={page.Bounds.Height}");
        });
    }

    [Fact]
    public void TestDiskPageCleanBarAndErrorBannerDoNotOverlapAndStayInsidePage()
    {
        OnUi(() =>
        {
            var report = FreshDiskReport();
            var diskSource = new SwitchableDiskSource { LoadFunc = () => report };
            var services = NewLiveServices(diskSource);
            services.Disk.RefreshBlocking();

            var panel = Show(services, AppRoute.Disk with { Anchor = RouteAnchors.DiskExpanded });
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            var box = page.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsEnabled && c.Content is null);
            box.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.NotEmpty(page.Selected);
            var scroll = page.GetVisualDescendants().OfType<ScrollPage>().Single();
            var container = Assert.IsType<Grid>(scroll.GetVisualParent());
            var cleanBar = container.Children.OfType<Control>().Single(c => Grid.GetRow(c) == 2);
            var scrollSpan = VerticalSpan(scroll, page);
            var cleanSpan = VerticalSpan(cleanBar, page);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height,
                $"extent={scroll.Extent.Height} viewport={scroll.Viewport.Height}");
            Assert.True(cleanSpan.Top >= scrollSpan.Bottom - 0.5 && cleanSpan.Top >= -0.5 &&
                        cleanSpan.Bottom <= page.Bounds.Height + 0.5,
                $"clean=[{cleanSpan.Top},{cleanSpan.Bottom}] scrollBottom={scrollSpan.Bottom} pageHeight={page.Bounds.Height}");

            diskSource.LoadFunc = () => throw new InvalidOperationException("disk scan timed out");
            services.Disk.RefreshBlocking();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Same(page, panel.CurrentPage);
            Assert.Equal("disk scan timed out", services.Disk.Error);
            scroll = page.GetVisualDescendants().OfType<ScrollPage>().Single();
            container = Assert.IsType<Grid>(scroll.GetVisualParent());
            var errorBlock = container.Children.OfType<Control>().Single(c => Grid.GetRow(c) == 0);
            cleanBar = container.Children.OfType<Control>().Single(c => Grid.GetRow(c) == 2);

            var errorSpan = VerticalSpan(errorBlock, page);
            scrollSpan = VerticalSpan(scroll, page);
            cleanSpan = VerticalSpan(cleanBar, page);
            Assert.True(errorSpan.Top >= -0.5 && errorSpan.Bottom <= scrollSpan.Top + 0.5,
                $"error=[{errorSpan.Top},{errorSpan.Bottom}] scrollTop={scrollSpan.Top}");
            Assert.True(scrollSpan.Bottom <= cleanSpan.Top + 0.5 && cleanSpan.Bottom <= page.Bounds.Height + 0.5,
                $"clean=[{cleanSpan.Top},{cleanSpan.Bottom}] scrollBottom={scrollSpan.Bottom} pageHeight={page.Bounds.Height}");
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height,
                $"extent={scroll.Extent.Height} viewport={scroll.Viewport.Height}");

            scroll.ScrollTo(double.MaxValue);
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var footerSpan = VerticalSpan(DiskFooter(page, report), page);
            Assert.True(footerSpan.Top >= scrollSpan.Top - 0.5 && footerSpan.Bottom <= scrollSpan.Bottom + 0.5,
                $"footer=[{footerSpan.Top},{footerSpan.Bottom}] scroll=[{scrollSpan.Top},{scrollSpan.Bottom}]");
            Assert.True(footerSpan.Bottom <= page.Bounds.Height + 0.5,
                $"footerBottom={footerSpan.Bottom} pageHeight={page.Bounds.Height}");
        });
    }

    [Fact]
    public void TestDiskPageRebuildKeepsScrollOffset()
    {
        OnUi(() =>
        {
            var report = FreshDiskReport();
            var diskSource = new SwitchableDiskSource { LoadFunc = () => report };
            var services = NewLiveServices(diskSource);
            services.Disk.RefreshBlocking();

            var panel = Show(services, AppRoute.Disk);
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var scroll = page.GetVisualDescendants().OfType<ScrollPage>().Single();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height,
                $"extent={scroll.Extent.Height} viewport={scroll.Viewport.Height}");
            var target = Math.Min(120, scroll.Extent.Height - scroll.Viewport.Height);
            Assert.True(target > 0);
            scroll.ScrollTo(target);
            Dispatcher.UIThread.RunJobs();
            var offset = scroll.VerticalOffset;
            Assert.Equal(target, offset, 1);

            page.Rebuild();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var rebuiltScroll = page.GetVisualDescendants().OfType<ScrollPage>().Single();
            Assert.Same(scroll, rebuiltScroll);
            Assert.Equal(offset, rebuiltScroll.VerticalOffset, 1);

            services.Disk.RefreshBlocking();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var refreshedScroll = page.GetVisualDescendants().OfType<ScrollPage>().Single();
            Assert.Same(rebuiltScroll, refreshedScroll);
            Assert.Equal(offset, refreshedScroll.VerticalOffset, 1);
        });
    }

    [Fact]
    public void TestDiskPageCheckBoxIsNotClippedAndUsesSlotSize()
    {
        OnUi(() =>
        {
            var services = NewServices(FreshDiskFile());
            services.Disk.RefreshBlocking();
            var panel = Show(services, AppRoute.Disk with { Anchor = RouteAnchors.DiskExpanded });
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var check = page.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsEnabled && c.Content is null);
            var normalRect = check.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "NormalRectangle");
            Assert.True(normalRect.Bounds.Width > 0 && normalRect.Bounds.Height > 0);
            var topLeft = normalRect.TranslatePoint(default, check);
            var bottomRight = normalRect.TranslatePoint(
                new Point(normalRect.Bounds.Width, normalRect.Bounds.Height), check);
            Assert.NotNull(topLeft);
            Assert.NotNull(bottomRight);
            Assert.True(topLeft!.Value.X >= -0.01 && topLeft.Value.Y >= -0.01 &&
                        bottomRight!.Value.X <= check.Bounds.Width + 0.01 &&
                        bottomRight.Value.Y <= check.Bounds.Height + 0.01,
                $"normalRect=[{topLeft},{bottomRight}] checkBounds={check.Bounds}");

            var layoutWidth = check.Bounds.Width + check.Margin.Left + check.Margin.Right;
            var layoutHeight = check.Bounds.Height + check.Margin.Top + check.Margin.Bottom;
            Assert.Equal(16, layoutWidth, 1);
            Assert.Equal(16, layoutHeight, 1);
        });
    }

    [Fact]
    public void TestDiskPageCleanButtonTextIsCentered()
    {
        OnUi(() =>
        {
            var services = NewServices(FreshDiskFile());
            services.Disk.RefreshBlocking();
            var panel = Show(services, AppRoute.Disk with { Anchor = RouteAnchors.DiskExpanded });
            var page = Assert.IsType<DiskPage>(panel.CurrentPage);
            var check = page.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsEnabled && c.Content is null);
            check.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var button = page.GetVisualDescendants().OfType<Button>()
                .Single(b => ToolTip.GetTip(b) as string == WindowsL10n.Tr("disk.clean_help"));
            AssertTextCenteredIn(button);

            typeof(DiskPage).GetField("_checking", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(page, true);
            page.Rebuild();
            Dispatcher.UIThread.RunJobs();
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var disabled = page.GetVisualDescendants().OfType<Border>()
                .Single(b => ToolTip.GetTip(b) as string == WindowsL10n.Tr("disk.clean_help"));
            AssertTextCenteredIn(disabled);
        });
    }

    private static void AssertTextCenteredIn(Control button)
    {
        var label = button.GetVisualDescendants().OfType<TextBlock>().Single();
        var topLeft = label.TranslatePoint(default, button);
        Assert.NotNull(topLeft);
        var labelCenterX = topLeft!.Value.X + label.Bounds.Width / 2;
        var labelCenterY = topLeft.Value.Y + label.Bounds.Height / 2;
        var buttonCenterX = button.Bounds.Width / 2;
        var buttonCenterY = button.Bounds.Height / 2;
        Assert.True(Math.Abs(labelCenterX - buttonCenterX) < 1.5,
            $"dx={Math.Abs(labelCenterX - buttonCenterX)} labelCenterX={labelCenterX} buttonCenterX={buttonCenterX}");
        Assert.True(Math.Abs(labelCenterY - buttonCenterY) < 1.5,
            $"dy={Math.Abs(labelCenterY - buttonCenterY)} labelCenterY={labelCenterY} buttonCenterY={buttonCenterY}");
    }
}
