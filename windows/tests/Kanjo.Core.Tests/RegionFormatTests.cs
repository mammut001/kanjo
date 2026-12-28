using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// Windows 的「区域」设置（小数逗号、佛历、别的负号）不影响界面：文字的格式只看应用内语言。
/// 0.5.2–0.6.26 在用逗号作小数点的系统上打不开面板：齿轮图标的路径是按系统格式拼的。
/// </summary>
public sealed class RegionFormatTests : KanjoTestCase
{
    private static readonly AppRoute[] Pages =
        [AppRoute.Overview, AppRoute.Agents, AppRoute.Disk, AppRoute.Settings, AppRoute.BucketDetail("unattributed")];

    /// <summary>德语、法语：小数逗号；沙特：另一种小数点；波斯：负号和历法；瑞典：U+2212 负号；土耳其：大小写；泰国：佛历；芬兰：时间用点。</summary>
    public static TheoryData<string> Regions => ["de-DE", "fr-FR", "ar-SA", "fa-IR", "sv-SE", "tr-TR", "th-TH", "fi-FI"];

    private static void In(string region, Action body)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
        try
        {
            body();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static List<string> PageTexts(string language)
    {
        var disk = Path.Combine(DefaultPaths.RepoRoot!, "ui", "fixtures", "disk-sample.json");
        var project = LoadFixture().Projects.MaxBy(p => p.Cost)!;
        var texts = new List<string>();
        foreach (var route in Pages.Append(AppRoute.Project(project.Id, 0)))
        {
            var settings = AppSettings.InMemory();
            settings.Set(SettingsKeys.AppLanguage, language);
            L10n.Store = settings;
            L10n.ResetCache();
            var services = new AppServices(settings, ["--snapshot", "--data", FixturePath, "--disk-data", disk], TempDir(),
                new FakeBackgroundScheduler(), new FakeLogWatcherFactory(), new FakePowerMonitor(),
                familyTokens: new InMemoryFamilyTokenStorage())
            {
                Clock = () => Ts("2026-10-23T09:05:00Z"),
            };
            services.LoadQuietly();
            services.Disk.RefreshBlocking();
            var panel = new PanelView(services, route);
            var window = TestWindows.Show(panel, Metrics.PanelWidth, Metrics.PanelHeight);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            texts.Add($"[{route.Kind}]");
            // 底栏「Updated HH:mm」在磁盘页用的是真实时钟，不比。
            texts.AddRange(panel.GetVisualDescendants().OfType<TextBlock>().Select(TextOf)
                .Where(text => !text.StartsWith("Updated ", StringComparison.Ordinal)));
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return texts;
    }

    private static string TextOf(TextBlock block) =>
        block.Inlines is { Count: > 0 } inlines ? inlines.Text ?? "" : block.Text ?? "";

    [Theory]
    [MemberData(nameof(Regions))]
    public void EveryPageOpensAndReadsTheSame(string region)
    {
        OnUi(() =>
        {
            List<string>? expected = null;
            In("", () => expected = PageTexts("en"));
            Assert.True(expected!.Count > 100);

            List<string>? found = null;
            In(region, () => found = PageTexts("en"));

            Assert.Equal(expected, found);
        });
    }

    [Theory]
    [MemberData(nameof(Regions))]
    public void TheGearIsTheSameShape(string region)
    {
        OnUi(() =>
        {
            Avalonia.Rect expected = default, found = default;
            In("", () => expected = Bounds());
            In(region, () => found = Bounds());

            Assert.Equal(expected, found);
            Assert.InRange(expected.Width, 10, 12);
        });

        static Avalonia.Rect Bounds() =>
            ((Avalonia.Controls.Shapes.Path)((Viewbox)Icons.Gear()).Child!).Data!.Bounds;
    }

    [Theory]
    [MemberData(nameof(Regions))]
    public void ClockTimesUseAColon(string region)
    {
        var time = new DateTimeOffset(2026, 10, 31, 9, 5, 0, DateTimeOffset.Now.Offset);
        In(region, () =>
        {
            Assert.Equal(time.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), ShortDate.Clock(time));
            Assert.Equal("Sat, Oct 31 at 09:05",
                QuotaResetRow.Stamp(new DateTimeOffset(2026, 10, 31, 9, 5, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
        });
    }

    /// <summary>启动时把整个进程固定下来，分析器看不到的地方（<c>$"{小数}"</c>）也不受系统区域影响；界面语言的判断照旧。</summary>
    [Fact]
    public void TheProcessIsPinnedAtStartUp()
    {
        var (culture, all, ui) = (CultureInfo.CurrentCulture, CultureInfo.DefaultThreadCurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("1,5", $"{1.5}");

            Program.PinFormats();

            Assert.Equal("1.5", $"{1.5}");
            string? other = null;
            var thread = new Thread(() => other = $"{-1.5} {new DateTime(2026, 12, 28):yyyy}");
            thread.Start();
            thread.Join();
            Assert.Equal("-1.5 2026", other);
            Assert.Equal("de-DE", CultureInfo.CurrentUICulture.Name);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.DefaultThreadCurrentCulture, CultureInfo.CurrentUICulture) = (culture, all, ui);
        }
    }
}
