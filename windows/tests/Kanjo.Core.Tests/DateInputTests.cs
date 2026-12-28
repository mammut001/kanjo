using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>自选日期框里手打的日期按应用语言读（框里就是这么显示的），弹出的月历也是，都不看系统区域。</summary>
public sealed class DateInputTests : KanjoTestCase
{
    private static void WithPicker(string lang, string region, DateTime selected, Action<CalendarDatePicker, TextBox> body) => OnUi(() =>
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
        try
        {
            var picker = DatePickerCulture.Create(lang, "From", selected);
            var other = new Button { Content = "elsewhere" };
            TestWindows.Show(new StackPanel { Children = { picker, other } }, 300, 90);
            Dispatcher.UIThread.RunJobs();
            body(picker, picker.GetVisualDescendants().OfType<TextBox>().Single());
            Assert.Equal(region, CultureInfo.CurrentCulture.Name);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    });

    public static TheoryData<string, string, string, string> Typed => new()
    {
        // 界面语言, 系统区域, 原来显示的（3 月 4 日）, 手打的（3 月 5 日）
        { "en", "en-GB", "3/4/2026", "3/5/2026" },
        { "en", "en-US", "3/4/2026", "3/5/2026" },
        { "en", "de-DE", "3/4/2026", "3/5/2026" },
        { "de", "en-US", "04.03.2026", "05.03.2026" },
        { "de", "", "04.03.2026", "05.03.2026" },
        { "fr", "", "04/03/2026", "05/03/2026" },
        { "es", "", "4/3/2026", "5/3/2026" },
        { "hi", "", "4/3/2026", "5/3/2026" },
        { "ja", "en-US", "2026/03/04", "2026/03/05" },
        { "zh-Hans", "th-TH", "2026/3/4", "2026/3/5" },
    };

    [Theory]
    [MemberData(nameof(Typed))]
    public void TypedDatesAreReadInTheAppLanguage(string lang, string region, string shown, string typed)
    {
        foreach (var byEnter in new[] { true, false })
        {
            WithPicker(lang, region, new DateTime(2026, 3, 4), (picker, box) =>
            {
                Assert.Equal(shown, box.Text);

                box.Focus();
                box.Text = typed;
                if (byEnter)
                {
                    box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = box });
                }
                else
                {
                    picker.FindAncestorOfType<StackPanel>()!.Children.OfType<Button>().Single().Focus();
                }
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(new DateTime(2026, 3, 5), picker.SelectedDate);
                Assert.Equal(typed, box.Text);
            });
        }
    }

    [Theory]
    [InlineData("de", "", "März 2026", DayOfWeek.Monday)]
    [InlineData("de", "en-US", "März 2026", DayOfWeek.Monday)]
    [InlineData("en", "fr-FR", "March 2026", DayOfWeek.Sunday)]
    [InlineData("ja", "th-TH", "2026年3月", DayOfWeek.Sunday)]
    public void TheCalendarIsInTheAppLanguage(string lang, string region, string header, DayOfWeek firstWeekday)
    {
        WithPicker(lang, region, new DateTime(2026, 3, 4), (picker, _) =>
        {
            picker.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var popup = picker.GetVisualDescendants().OfType<Popup>().Single();
            var calendar = popup.Child!.GetSelfAndVisualDescendants().OfType<Avalonia.Controls.Calendar>().Single();
            var item = calendar.GetVisualDescendants().OfType<CalendarItem>().Single();
            Assert.Equal(header, item.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_HeaderButton").Content);
            var titles = item.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "PART_MonthView").Children
                .Where(c => Grid.GetRow(c) == 0).OrderBy(Grid.GetColumn).Select(c => c.DataContext as string).ToList();
            Assert.Equal(firstWeekday, calendar.FirstDayOfWeek);
            var names = Fmt.CultureFor(lang).DateTimeFormat.ShortestDayNames;
            Assert.Equal(Enumerable.Range((int)firstWeekday, 7).Select(day => names[day % 7]), titles);
        });
    }
}
