using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Kanjo.Core;
using Microsoft.Win32.SafeHandles;

namespace Kanjo.App;

/// <summary>
/// 应用因为没处理的异常要退出时：把经过写进一份文件，再用系统提示框告诉用户。
/// Mac 上这两件事由系统的「意外退出」窗口做；Windows 的图形程序没有控制台，不做的话托盘图标就这么消失，
/// 用户和开发者都没有任何线索。文件只留在本机，不会发到任何地方。
/// </summary>
public static class CrashReport
{
    public const string FileName = "last-crash.txt";

    private static readonly CrashNotice Notice = new();

    /// <summary>和设置放在一起（<c>%APPDATA%\Kanjo</c>）；只留最近一次。</summary>
    public static string DefaultPath => Path.Combine(AppSettings.DefaultDirectory(), FileName);

    /// <summary>
    /// 后台线程的异常，和系统消息回调里的异常（例如点托盘图标），都不经过 <see cref="Program.Main"/> 的 catch；
    /// 在进程被结束之前报告。
    /// </summary>
    public static void Install() =>
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error) Report(error);
        };

    /// <summary>写文件、提示用户、收尾；一次运行只提示一次，用户关掉提示后才返回。自己绝不抛异常。</summary>
    public static void Report(Exception error) => Notice.Run(() =>
    {
        var path = DefaultPath;
        var message = Message(Write(error, path) ? path : null);
        // 没有桌面的会话（服务、远程任务）里提示框没人能关，会让进程一直挂着。
        return OperatingSystem.IsWindows() && Environment.UserInteractive
            ? () => _ = MessageBoxW(IntPtr.Zero, message, "Kanjo", IconError | SetForeground | TopMost)
            : null;
    }, KanjoApplication.CleanUpAfterCrash);

    public static bool Write(Exception error, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Text(error, DateTimeOffset.Now), new UTF8Encoding(false));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>版本、时间、系统和异常本身。系统「区域」也写上：只在某些区域出现的问题，从英文机器上看不出来。</summary>
    public static string Text(Exception error, DateTimeOffset now) => string.Join(Environment.NewLine,
        $"Kanjo {AppVersion.Current}",
        now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
        $"{RuntimeInformation.OSDescription}, {RuntimeInformation.RuntimeIdentifier}, {RuntimeInformation.FrameworkDescription}",
        $"region {Region()}, system language {CultureInfo.CurrentUICulture.Name}",
        "",
        error.ToString(),
        "");

    public static string Message(string? path)
    {
        try
        {
            var message = WindowsL10n.Tr("crash.message");
            return path is null ? message : message + "\n\n" + WindowsL10n.Tr("crash.details", path);
        }
        catch (Exception)
        {
            // 出错的可能正是读设置或语言的那部分。
            return "Kanjo ran into a problem and has to close." + (path is null ? "" : "\n\n" + path);
        }
    }

    /// <summary>直接问系统，不看 <see cref="CultureInfo.CurrentCulture"/>：那个值应用自己可以改。</summary>
    private static string Region()
    {
        if (!OperatingSystem.IsWindows()) return CultureInfo.CurrentCulture.Name;
        var name = new char[85]; // LOCALE_NAME_MAX_LENGTH
        var length = GetUserDefaultLocaleName(name, name.Length);
        return length > 1 ? new string(name, 0, length - 1) : "unknown";
    }

    private const uint IconError = 0x10, SetForeground = 0x10000, TopMost = 0x40000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetUserDefaultLocaleName([Out] char[] name, int length);
}

/// <summary>
/// 只显示一次的提示；报告错误的每个线程都等到它关闭。出错后往往马上有第二个错误（每次重画都失败的控件、
/// 用到已经释放的服务的界面），那个线程一返回，进程就带着还没看清的提示一起结束了。
/// </summary>
public sealed class CrashNotice
{
    private readonly ManualResetEvent _closed = new(false);
    private int _started;

    /// <param name="prepare">返回显示提示的方法（到用户关闭才返回）；不用显示时返回 null。</param>
    /// <param name="cleanUp">提示出现后做的收尾。它自己再出错时，提示已经在屏幕上了。</param>
    public void Run(Func<Action?> prepare, Action cleanUp)
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            Show(prepare);
            cleanUp();
        }
        WaitWithoutMessages();
    }

    private void Show(Func<Action?> prepare)
    {
        try
        {
            if (prepare() is { } show)
            {
                // 自己的线程：放在出错的线程上，提示框的消息循环会接着跑界面的工作。
                new Thread(() =>
                {
                    try
                    {
                        show();
                    }
                    finally
                    {
                        _closed.Set();
                    }
                }) { IsBackground = true, Name = "Kanjo crash message" }.Start();
                return;
            }
        }
        catch (Exception)
        {
            // 连提示都显示不了：直接结束。
        }
        _closed.Set();
    }

    /// <summary>.NET 自己的等待（<c>Thread.Join</c>、<c>WaitOne</c>）在界面线程上还会处理系统消息，窗口又会重画。</summary>
    private void WaitWithoutMessages()
    {
        if (OperatingSystem.IsWindows()) _ = WaitForSingleObject(_closed.SafeWaitHandle, uint.MaxValue);
        else _closed.WaitOne();
    }

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
