using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 年度账单和自选日期的界面测试：图的版式（540 宽、不截断、三种风格）、打码（图里和窗口里都不能露真名）、
/// 日历按钮 / From-To 行的行为，以及面板底栏的账单按钮。数据是仓库里的示例 <c>sample.json</c>（项目名是虚构的）。
/// </summary>
public sealed class RecapStudioTests : KanjoTestCase
{
    private static readonly RecapStyle[] Styles = [RecapStyle.Dark, RecapStyle.Light, RecapStyle.Receipt];

    private static AppServices NewServices(AppSettings settings)
    {
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir());
        services.LoadQuietly();
        return services;
    }

    private static IReadOnlyList<string> FixtureProjectNames() => LoadFixture().Projects.Select(p => p.Name).ToList();

    /// <summary>图里所有画出来的文字：普通 TextBlock，以及中间省略的项目名（<see cref="MiddleTruncatedText"/>，它的 Text 是完整的）。</summary>
    internal static List<string> ImageTexts(Visual view) =>
        view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")
            .Concat(view.GetVisualDescendants().OfType<MiddleTruncatedText>().Select(t => t.Text))
            .ToList();

    /// <summary>等后台算完图（<see cref="RecapStudioView.IsReady"/> 且满足 <paramref name="done"/>）。</summary>
    private static void WaitFor(RecapStudioView view, Func<bool> done)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!(view.IsReady && done()) && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>左键在控件中心按下再松开（<see cref="Clickable"/> 要先按下才算点击）。</summary>
    private static void Click(Control control, Window window)
    {
        window.UpdateLayout();
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void AClosedWindowWaitsUntilItIsOpenedAgain()
    {
        OnUi(() =>
        {
            var services = NewServices(AppSettings.InMemory());
            var view = new RecapStudioView(services);
            var window = TestWindows.Show(view, RecapStudioView.ViewSize.Width, RecapStudioView.ViewSize.Height);
            try
            {
                WaitFor(view, () => view.CurrentOptions is not null);
                Assert.Equal(5, view.CurrentOptions!.TopCount);

                window.Hide();
                services.Settings.Set(SettingsKeys.RecapTopCount, 3);
                services.NotifyChanged();
                for (var i = 0; i < 50; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                Assert.Equal(5, view.CurrentOptions.TopCount);

                window.Show();
                // 选项变了：旧图马上收走，新图算好之前不能复制。
                Assert.False(view.IsReady);
                Assert.Null(view.CurrentImage);
                WaitFor(view, () => view.CurrentOptions.TopCount == 3);
                Assert.Equal(3, view.CurrentOptions.TopCount);

                // 什么都没改：图一直在，不闪一下。
                window.Hide();
                window.Show();
                Assert.True(view.IsReady);
            }
            finally
            {
                window.Close();
            }
        });
    }

    // MARK: - 图

    [Fact]
    public void EveryStyleLaysOutAtTheMacWidthWithoutClippingText()
    {
        OnUi(() =>
        {
            var recap = UsageRecap.Build(LoadFixture(), RecapOptions.ForYear(2026))!;
            foreach (var style in Styles)
            {
                var view = new RecapImageView(recap, style);
                var window = TestWindows.ShowSizedToContent(view);
                try
                {
                    view.Measure(Size.Infinity);
                    view.Arrange(new Rect(view.DesiredSize));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(RecapImageView.CardWidth, view.Bounds.Width);
                    Assert.True(view.Bounds.Height >= 300, $"{style} height = {view.Bounds.Height}");

                    // 不换行、也没标省略号的文字，必须整段放得下（否则被切掉了）。
                    foreach (var text in view.GetVisualDescendants().OfType<TextBlock>())
                    {
                        if (string.IsNullOrEmpty(text.Text) || text.TextWrapping != TextWrapping.NoWrap) continue;
                        if (text.TextTrimming != TextTrimming.None) continue;
                        var natural = Kanjo.App.Type.MeasureWidth(text.Text, text.FontSize, text.FontWeight, text.FontFamily);
                        Assert.True(text.Bounds.Width >= natural - 1.5,
                            $"{style}: '{text.Text}' is {text.Bounds.Width:F1} wide, needs {natural:F1}");
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    [Theory]
    [InlineData(RecapStyle.Dark)]
    [InlineData(RecapStyle.Light)]
    [InlineData(RecapStyle.Receipt)]
    public void MaskedImageNeverShowsARealProjectName(RecapStyle style)
    {
        OnUi(() =>
        {
            var masked = UsageRecap.Build(LoadFixture(), RecapOptions.ForYear(2026, maskNames: true))!;
            var view = new RecapImageView(masked, style);
            var window = TestWindows.ShowSizedToContent(view);
            try
            {
                view.Measure(Size.Infinity);
                view.Arrange(new Rect(view.DesiredSize));
                var texts = ImageTexts(view);
                // 收入（Receipt）里名字前面有序号「1. 」，所以按包含判断。
                var placeholder = L10n.Tr("recap.masked_name", "A");
                Assert.Contains(texts, t => t.Contains(placeholder, StringComparison.Ordinal));
                foreach (var name in FixtureProjectNames())
                {
                    Assert.DoesNotContain(texts, t => t.Contains(name, StringComparison.OrdinalIgnoreCase));
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void UnmaskedImageShowsRealProjectNames()
    {
        OnUi(() =>
        {
            var recap = UsageRecap.Build(LoadFixture(), RecapOptions.ForYear(2026))!;
            var view = new RecapImageView(recap, RecapStyle.Dark);
            var window = TestWindows.ShowSizedToContent(view);
            try
            {
                view.Measure(Size.Infinity);
                view.Arrange(new Rect(view.DesiredSize));
                var texts = ImageTexts(view);
                Assert.Contains(recap.TopProjects[0].Name, texts);
            }
            finally
            {
                window.Close();
            }
        });
    }

    // MARK: - 窗口

    [Fact]
    public void StudioRendersTheDefaultYearAndMasksOnlyTheImage()
    {
        OnUi(() =>
        {
            var services = NewServices(Settings);
            Settings.Set(SettingsKeys.RecapMaskNames, true);
            var view = new RecapStudioView(services);
            var window = TestWindows.Show(view, RecapStudioView.ViewSize.Width, RecapStudioView.ViewSize.Height);
            try
            {
                // 无头测试里位图编码是空操作，所以这里只断言选项；图本身在 RecapImageView 的测试里量。
                WaitFor(view, () => view.CurrentOptions is not null);
                Assert.Equal(UsageRecap.DefaultYear(services.Report!), view.CurrentOptions!.Year);
                Assert.True(view.CurrentOptions!.MaskNames);
                Assert.True(view.CurrentImage is null || view.CurrentImage.Width == 1080);

                // 窗口标题和界面上的提示文字都不带真名（项目列表本身仍显示真名，供勾选；它没有提示文字）。
                var title = L10n.Tr("recap.window_title");
                var tips = view.GetVisualDescendants().OfType<Control>()
                    .Select(c => ToolTip.GetTip(c) as string).Where(t => t is not null).Select(t => t!).ToList();
                foreach (var name in FixtureProjectNames())
                {
                    Assert.DoesNotContain(name, title, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(tips, t => t.Contains(name, StringComparison.OrdinalIgnoreCase));
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void CustomPeriodWritesTheRangeAndRemembersIt()
    {
        OnUi(() =>
        {
            var services = NewServices(Settings);
            var view = new RecapStudioView(services);
            var window = TestWindows.Show(view, RecapStudioView.ViewSize.Width, RecapStudioView.ViewSize.Height);
            try
            {
                WaitFor(view, () => view.CurrentOptions is not null);
                var period = view.GetVisualDescendants().OfType<ComboBox>().First();
                period.SelectedIndex = period.ItemCount - 1; // 「Custom dates」排在最后
                // 年份的选项也是 custom: 形式（整年），所以等的是「不再是整年」。
                WaitFor(view, () => view.CurrentOptions?.Year is null);

                // 第一次选自选：最近 30 天（Mac 的 recentMonth）；只有在 From / To 里改过的日期才会记作「上次的自选」。
                var expected = CustomRange.RecentMonth(services.Report!);
                Assert.Equal(expected.Raw, view.CurrentOptions!.Range.Raw);
                Assert.Null(view.CurrentOptions.Year);
                Assert.Equal("", Settings.Str(SettingsKeys.LastCustomRange, ""));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void OverviewUnderACustomRangeShowsFromToAndACalendarSelectedButton()
    {
        OnUi(() =>
        {
            Settings.Set(SettingsKeys.TimeRange, "custom:2026-03-01..2026-03-31");
            var services = NewServices(Settings);
            var page = new OverviewPage(services, null, snapshot: false);
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
            try
            {
                Dispatcher.UIThread.RunJobs();
                var fields = page.GetVisualDescendants().OfType<CustomRangeFields>().ToList();
                Assert.Single(fields);
                var dates = fields[0].GetVisualDescendants().OfType<CalendarDatePicker>().ToList();
                Assert.Equal(2, dates.Count);
                Assert.Equal(new DateTime(2026, 3, 1), dates[0].SelectedDate);
                Assert.Equal(new DateTime(2026, 3, 31), dates[1].SelectedDate);

                var calendar = page.GetVisualDescendants().OfType<Clickable>()
                    .Single(c => AutomationProperties.GetName(c) == L10n.Tr("timerange.custom"));
                Assert.NotNull(calendar);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void CalendarButtonStartsTheLastRemembered30DayWindowOnce()
    {
        OnUi(() =>
        {
            var services = NewServices(Settings);
            var report = services.Report!;
            var changes = 0;
            var button = CustomRangeControls.CalendarButton(Settings, report, TimeRange.All, () => changes++);
            var window = TestWindows.Show(button, 60, 40);
            try
            {
                Click(button, window);
                Assert.Equal(1, changes);
                var expected = CustomRange.RecentMonth(report).Raw;
                Assert.Equal(expected, Settings.Str(SettingsKeys.TimeRange, ""));
                Assert.Equal("", Settings.Str(SettingsKeys.LastCustomRange, ""));

                // 已经在自选日期时点它不动。
                var selected = CustomRangeControls.CalendarButton(Settings, report, TimeRange.Custom, () => changes++);
                var window2 = TestWindows.Show(selected, 60, 40);
                try
                {
                    Click(selected, window2);
                    Assert.Equal(1, changes);
                }
                finally
                {
                    window2.Close();
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void FromDatePastToStaysInsideTheRange()
    {
        OnUi(() =>
        {
            CustomRange? changed = null;
            var fields = new CustomRangeFields(CustomRange.Create("2026-03-01", "2026-03-31")!, next => changed = next);
            var window = TestWindows.Show(fields, 400, 40);
            try
            {
                var from = fields.GetVisualDescendants().OfType<CalendarDatePicker>().First();
                from.SelectedDate = new DateTime(2026, 4, 10);
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(changed);
                Assert.Equal("2026-04-10", changed!.First);
                Assert.Equal("2026-04-10", changed.Last);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PanelFooterShowsTheRecapButtonOnlyOnOverviewAndAgentsWithAReport()
    {
        OnUi(() =>
        {
            var services = NewServices(Settings);
            var recapTip = L10n.Tr("menu.recap");
            Clickable? FindRecap(PanelView panel) => panel.GetVisualDescendants().OfType<Clickable>()
                .SingleOrDefault(c => ToolTip.GetTip(c) as string == recapTip);

            var overview = new PanelView(services, AppRoute.Overview);
            var window = TestWindows.Show(overview, Metrics.PanelWidth, Metrics.PanelHeight);
            try
            {
                Dispatcher.UIThread.RunJobs();
                var button = FindRecap(overview);
                Assert.NotNull(button);
                Assert.True(button!.IsVisible);
                Assert.True(button.IsEnabled);
            }
            finally
            {
                window.Close();
            }

            var settings = new PanelView(services, AppRoute.Settings);
            var window2 = TestWindows.Show(settings, Metrics.PanelWidth, Metrics.PanelHeight);
            try
            {
                Dispatcher.UIThread.RunJobs();
                var button = FindRecap(settings);
                Assert.NotNull(button);
                Assert.False(button!.IsVisible);
            }
            finally
            {
                window2.Close();
            }
        });
    }

    [Fact]
    public void AppServicesReportsTheCustomRangeOnlyForAValidValue()
    {
        OnUi(() =>
        {
            Settings.Set(SettingsKeys.TimeRange, "custom:2026-03-01..2026-03-31");
            Assert.Equal(TimeRange.Custom, NewServices(Settings).Range);

            Settings.Set(SettingsKeys.TimeRange, "custom:2026-02-30..2026-03-01");
            Assert.Equal(TimeRange.All, NewServices(Settings).Range);
        });
    }
}
