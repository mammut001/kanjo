using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using Kanjo.Core;

namespace Kanjo.App.Views;

/// <summary>
/// 自选日期框的文化：<see cref="CalendarDatePicker"/> 的文本格式和弹出的月历都按 <see cref="CultureInfo.CurrentCulture"/> 取，
/// 而月历是在套模板 / 挂到树上 / 测量 / 改属性时才生成的。所以这里的子类在这几个时机都临时换成应用语言的文化
/// （<see cref="Fmt.CultureFor"/>），不跟操作系统的区域设置走。
/// </summary>
public sealed class LocalizedCalendarDatePicker : CalendarDatePicker
{
    // 基类构造时就会设属性（进 OnPropertyChanged），那时字段还没赋值，所以允许为空。
    private readonly CultureInfo? _culture;

    public LocalizedCalendarDatePicker(CultureInfo culture)
    {
        _culture = culture;
    }

    // 主题按类型精确匹配：子类要沿用 CalendarDatePicker 的模板，否则套不上任何样式。
    protected override System.Type StyleKeyOverride => typeof(CalendarDatePicker);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        using var _ = DatePickerCulture.Enter(_culture);
        base.OnAttachedToVisualTree(e);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        using var _ = DatePickerCulture.Enter(_culture);
        base.OnApplyTemplate(e);
        // 默认模板的按钮画了一个带今天日号的小日历，在紧凑的框里只剩「• 24」一团；换成一个下拉箭头。
        if (e.NameScope.Find<Button>("PART_Button") is { } button)
        {
            button.Template = new FuncControlTemplate<Button>((_, _) => new Border
            {
                Background = Avalonia.Media.Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = "▾",
                    FontSize = DatePickerCulture.FieldFontSize,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                },
            });
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        using var _ = DatePickerCulture.Enter(_culture);
        base.OnPropertyChanged(change);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        using var _ = DatePickerCulture.Enter(_culture);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        using var _ = DatePickerCulture.Enter(_culture);
        return base.ArrangeOverride(finalSize);
    }
}

/// <summary>自选日期框：紧凑、数字式的日期（应用语言的短日期格式），两端都是无障碍名称 From / To。</summary>
public static class DatePickerCulture
{
    /// <summary>窄一点的字号和高度：一行放下「From 〔日期〕 – To 〔日期〕」，不跟 Mac 的步进框抢宽度。</summary>
    public const double FieldFontSize = 11;
    public const double FieldHeight = 26;
    public const double FieldWidth = 116;

    /// <summary>
    /// 按应用语言建一个日期框（短日期格式，如 en「9/24/2026」、ja「2026/09/24」、de「24.09.2026」），
    /// 并把无障碍名称设成 <paramref name="accessibleName"/>（From / To）。
    /// </summary>
    public static CalendarDatePicker Create(string lang, string accessibleName, DateTime? selected)
    {
        var culture = Fmt.CultureFor(lang);
        // 基类在构造函数里就按当前文化定下每周从星期几开始，所以构造也要在目标文化里。
        var picker = WithCulture(culture, () => new LocalizedCalendarDatePicker(culture)
        {
            FontSize = FieldFontSize,
            Height = FieldHeight,
            Width = FieldWidth,
            SelectedDateFormat = CalendarDatePickerFormat.Custom,
            CustomDateFormatString = ShortPattern(culture),
        });
        // 先写日期（在目标文化里）再挂事件：构造时不会把程序设的日期当成用户改动。
        WithCulture(culture, () =>
        {
            picker.SelectedDate = selected;
            picker.ApplyTemplate();
            picker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return 0;
        });
        AutomationProperties.SetName(picker, accessibleName);
        return picker;
    }

    /// <summary>
    /// 应用语言的短日期格式，只含数字和分隔符（不带星期、不带月份名）。
    /// 格式里不加引号的「/」会换成当前文化的分隔符（德语区域是「.」），所以换成它在这种语言里的样子并加引号。
    /// </summary>
    public static string ShortPattern(CultureInfo culture) =>
        culture.DateTimeFormat.ShortDatePattern.Replace("/", "'" + culture.DateTimeFormat.DateSeparator + "'",
            StringComparison.Ordinal);

    /// <summary>临时切换当前线程的文化，释放时还原；文化为空时什么都不做。</summary>
    public static IDisposable Enter(CultureInfo? culture)
    {
        if (culture is null) return new CultureScope(null, null);
        var scope = new CultureScope(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        return scope;
    }

    /// <summary>临时切换当前线程的文化执行 <paramref name="build"/>，结束后还原；文化为空时原样执行。</summary>
    public static T WithCulture<T>(CultureInfo? culture, Func<T> build)
    {
        using var _ = Enter(culture);
        return build();
    }

    private sealed class CultureScope(CultureInfo? previous, CultureInfo? previousUi) : IDisposable
    {
        public void Dispose()
        {
            if (previous is null || previousUi is null) return;
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }
}
