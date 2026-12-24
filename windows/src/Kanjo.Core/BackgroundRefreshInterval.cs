using System.Runtime.InteropServices;

namespace Kanjo.Core;

/// <summary>设置里的「Background refresh」档位（Mac 的 <c>BackgroundRefreshInterval</c>）：30 秒 / 1 / 5 / 10 分钟。</summary>
public static class BackgroundRefreshInterval
{
    public const int DefaultSeconds = 60;

    public static IReadOnlyList<int> Choices { get; } = [30, 60, 300, 600];

    /// <summary>不认识的存档值按默认值处理。</summary>
    public static int Resolve(int seconds) => Choices.Contains(seconds) ? seconds : DefaultSeconds;

    public static TimeSpan From(AppSettings settings) => TimeSpan.FromSeconds(
        Resolve(settings.Int(SettingsKeys.BackgroundRefreshSeconds, DefaultSeconds)));

    public static string Label(int seconds) => L10n.Tr(Resolve(seconds) switch
    {
        30 => "settings.background_refresh.30s",
        300 => "settings.background_refresh.5m",
        600 => "settings.background_refresh.10m",
        _ => "settings.background_refresh.1m",
    });
}

/// <summary>
/// 「系统忙不忙」：忙的时候后台刷新先等着（Mac 的 <c>SystemBusy</c>）。
/// Mac 看热状态和 load average；Windows 没有这两样，用整机 CPU 占用近似。
/// </summary>
public static class SystemBusy
{
    public const double BusyCpuFraction = 0.9;

    /// <summary>取一小段时间的整机 CPU 占用，判断是否繁忙。会阻塞约半秒，只在后台线程上调用。</summary>
    public static bool IsBusyNow()
    {
        if (!OperatingSystem.IsWindows() || Sample() is not { } before) return false;
        Thread.Sleep(500);
        return Sample() is { } after && IsBusy(after.Idle - before.Idle, after.Total - before.Total);
    }

    /// <summary>空闲时间与总时间的增量 → 是否繁忙。</summary>
    public static bool IsBusy(long idleDelta, long totalDelta) =>
        totalDelta > 0 && 1.0 - (double)idleDelta / totalDelta >= BusyCpuFraction;

    private static (long Idle, long Total)? Sample() =>
        // kernel 时间里已经包含 idle。
        GetSystemTimes(out var idle, out var kernel, out var user) ? (idle, kernel + user) : null;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);
}
