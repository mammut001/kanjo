using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Kanjo.App;

/// <summary>
/// 只在控件所在的窗口开着时才走的计时器。面板收起只是把窗口藏起来，页面还挂在上面，
/// 普通计时器会在后台一直转下去，直到下次弹出。
/// </summary>
internal static class ShownTimer
{
    public static void Run(Control owner, TimeSpan interval, Action tick)
    {
        DispatcherTimer? timer = null;
        TopLevel? host = null;

        void Update()
        {
            var shown = host is { IsVisible: true };
            if (shown == timer is not null) return;
            if (!shown)
            {
                timer!.Stop();
                timer = null;
                return;
            }
            tick();
            timer = new DispatcherTimer { Interval = interval };
            timer.Tick += (_, _) => tick();
            timer.Start();
        }

        void OnHostChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty) Update();
        }

        void Watch(TopLevel? next)
        {
            if (host is not null) host.PropertyChanged -= OnHostChanged;
            host = next;
            if (host is not null) host.PropertyChanged += OnHostChanged;
            Update();
        }

        owner.AttachedToVisualTree += (_, _) => Watch(TopLevel.GetTopLevel(owner));
        owner.DetachedFromVisualTree += (_, _) => Watch(null);
    }
}
