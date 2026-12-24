using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 年度账单与自选日期的 Mac 对齐：项目名中间省略（三种图 + 窗口列表）、From / To 不画出来但保留无障碍名称、
/// 日期框跟随应用语言的文化，以及窗口的几个评审修复（保存原子写入、深浅色切换）。
/// </summary>
public sealed class RecapParityTests : KanjoTestCase
{
    private static AppServices NewServices(AppSettings settings)
    {
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir());
        services.LoadQuietly();
        return services;
    }

    [Theory]
    [InlineData(RecapStyle.Dark)]
    [InlineData(RecapStyle.Light)]
    [InlineData(RecapStyle.Receipt)]
    public void ProjectNamesAreMiddleTruncatedInEveryImageStyle(RecapStyle style)
    {
        OnUi(() =>
        {
            var recap = UsageRecap.Build(LoadFixture(), RecapOptions.ForYear(2026))!;
            var view = new RecapImageView(recap, style);
            var window = TestWindows.ShowSizedToContent(view);
            try
            {
                view.Measure(Size.Infinity);
                view.Arrange(new Rect(view.DesiredSize));
                var middle = view.GetVisualDescendants().OfType<MiddleTruncatedText>().Select(t => t.Text).ToList();
                var top = recap.TopProjects[0].Name;
                var expected = style == RecapStyle.Receipt ? $"1. {top}" : top; // 小票的序号和名字在同一行
                Assert.Contains(expected, middle);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MiddleTruncationKeepsTheHeadAndTheTailOfALongName()
    {
        OnUi(() =>
        {
            var longName = "very-long-project-name-for-the-recap-card-" + new string('x', 40) + "-tail";
            var text = new MiddleTruncatedText(longName, 13, null, Kanjo.App.Type.Font, FontWeight.SemiBold);
            var window = TestWindows.Show(text, 120, 20);
            try
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                // 文字本身保留完整名字（不能因为省略而丢掉，也不能在别处露出被打码的部分）。
                Assert.Equal(longName, text.Text);
                Assert.True(text.Bounds.Width <= 120.5);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void CustomRangeFieldsDoNotDrawFromOrToButKeepTheirAccessibleNames()
    {
        OnUi(() =>
        {
            var fields = new CustomRangeFields(CustomRange.Create("2026-03-01", "2026-03-31")!, _ => { });
            var window = TestWindows.Show(fields, 400, 40);
            try
            {
                Dispatcher.UIThread.RunJobs();
                var from = L10n.Tr("timerange.custom.from");
                var to = L10n.Tr("timerange.custom.to");
                var drawn = fields.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                Assert.DoesNotContain(from, drawn);
                Assert.DoesNotContain(to, drawn);

                var dates = fields.GetVisualDescendants().OfType<CalendarDatePicker>().ToList();
                Assert.Equal(2, dates.Count);
                Assert.Equal(from, AutomationProperties.GetName(dates[0]));
                Assert.Equal(to, AutomationProperties.GetName(dates[1]));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void DatePickerCultureBuildsInTheAppLanguageAndRestoresTheOsCulture()
    {
        OnUi(() =>
        {
            var before = CultureInfo.CurrentCulture;
            var seen = DatePickerCulture.WithCulture(Fmt.CultureFor("ja"), () => CultureInfo.CurrentCulture.Name);
            Assert.Equal("ja-JP", seen);
            Assert.Equal(before.Name, CultureInfo.CurrentCulture.Name);

            var picker = DatePickerCulture.Create("de", "Von", new DateTime(2026, 3, 1));
            Assert.Equal("Von", AutomationProperties.GetName(picker));
            Assert.Equal(before.Name, CultureInfo.CurrentCulture.Name);
        });
    }

    [Theory]
    [InlineData("ja", "2026/03/01")]
    [InlineData("de", "01.03.2026")]
    [InlineData("zh-Hans", "2026/3/1")]
    [InlineData("en", "3/1/2026")]
    public void CompactDatePickerShowsTheShortNumericDateOfTheAppLanguage(string lang, string expected)
    {
        OnUi(() =>
        {
            var picker = DatePickerCulture.Create(lang, "Von", new DateTime(2026, 3, 1));
            var window = TestWindows.Show(picker, 300, 40);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(expected, picker.Text);
                Assert.Equal(DatePickerCulture.FieldHeight, picker.Height);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void CustomRangeFieldsStayOnOneRowInEveryAppLanguage()
    {
        OnUi(() =>
        {
            var before = Settings.Str(SettingsKeys.AppLanguage, "en");
            try
            {
                foreach (var lang in new[] { "en", "zh-Hans", "fr", "ja", "de", "es", "hi" })
                {
                    Settings.Set(SettingsKeys.AppLanguage, lang);
                    L10n.ResetCache();
                    var fields = new CustomRangeFields(CustomRange.Create("2026-09-24", "2026-10-23")!, _ => { });
                    // 360 pt 的面板宽度：两个日期框和「–」必须在一行里放得下，不能折到下一行。
                    fields.Measure(new Size(360, double.PositiveInfinity));
                    Assert.True(fields.DesiredSize.Width <= 360, $"{lang}: width {fields.DesiredSize.Width}");
                    Assert.True(fields.DesiredSize.Height <= DatePickerCulture.FieldHeight + 1, $"{lang}: height {fields.DesiredSize.Height}");

                    var window = TestWindows.Show(fields, 360, 40);
                    try
                    {
                        Dispatcher.UIThread.RunJobs();
                        var dates = fields.GetVisualDescendants().OfType<CalendarDatePicker>().ToList();
                        Assert.Equal(2, dates.Count);
                        Assert.Equal(new DateTime(2026, 9, 24), dates[0].SelectedDate);
                        Assert.Equal(new DateTime(2026, 10, 23), dates[1].SelectedDate);
                        // 短日期只有数字和分隔符，没有月份名，所以任何语言都不会撑宽。
                        foreach (var d in dates)
                            Assert.Matches(@"^[0-9./\-]+$", d.Text ?? "");
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                Settings.Set(SettingsKeys.AppLanguage, before);
                L10n.ResetCache();
            }
        });
    }

    [Fact]
    public void StudioProjectRowsUseMiddleTruncation()
    {
        OnUi(() =>
        {
            var services = NewServices(Settings);
            var view = new RecapStudioView(services);
            var window = TestWindows.Show(view, RecapStudioView.ViewSize.Width, RecapStudioView.ViewSize.Height);
            try
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                while (!view.IsReady && DateTime.UtcNow < deadline)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                Dispatcher.UIThread.RunJobs();
                var names = view.GetVisualDescendants().OfType<MiddleTruncatedText>().Select(t => t.Text).ToList();
                Assert.NotEmpty(names);
                Assert.Contains(FixtureProjectNamesFor(services), n => names.Contains(n));
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static IEnumerable<string> FixtureProjectNamesFor(AppServices services) =>
        services.Report is { } report ? report.Projects.Select(p => p.Name) : [];

    [Fact]
    public void AtomicWriteReplacesTheFileAndLeavesNoTemporaryFiles()
    {
        var dir = Path.Combine(TempDir(), "recap-atomic");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "kanjo-2026.png");
        File.WriteAllBytes(path, [1, 2, 3]);

        RecapStudioView.WriteAtomically(path, [9, 8, 7, 6]);

        Assert.Equal(new byte[] { 9, 8, 7, 6 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }
}
