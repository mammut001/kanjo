using Microsoft.Win32;

namespace Kanjo.Core;

/// <summary>「登录时打开」的状态（Mac 的 <c>LoginItemStatus</c> 去掉 requiresApproval：Windows 没有那一步，停用就是在任务管理器里停用）。</summary>
public enum LaunchAtLoginStatus
{
    Enabled,
    Disabled,
    /// <summary>没有稳定的启动器（开发运行、解压运行、便携版）：这一行不显示。</summary>
    Unavailable,
}

/// <summary>
/// 登录时启动用到的两个注册表位置的读写（生产走 <see cref="RegistryStartupStore"/>，测试用假实现）。
/// 只碰 HKCU：不需要管理员权限，也不影响其他用户。
/// </summary>
public interface IStartupRegistry
{
    /// <summary><c>Run\Kanjo</c> 的值；没有就是 null。</summary>
    string? ReadRunValue();

    /// <summary>写入 <c>Run\Kanjo</c>。失败抛异常（设置页会把原因显示出来）。</summary>
    void WriteRunValue(string command);

    /// <summary>删除 <c>Run\Kanjo</c>（没有也不报错）。</summary>
    void DeleteRunValue();

    /// <summary>
    /// 任务管理器「启动」页里的开关：true = 启用，false = 被用户停用，null = 没有记录（等同启用）。
    /// </summary>
    bool? ReadApproval();

    /// <summary>删除 <c>StartupApproved\Run\Kanjo</c>，让它回到「没有记录」（没有也不报错）。</summary>
    void DeleteApproval();
}

/// <summary>
/// 「登录时打开」的纯逻辑（Mac 的 <c>LoginItemController</c>）：状态每次从系统读，不写进设置文件。
/// 默认关；任务管理器里被停用时显示为关；开启会清掉那条停用记录。
/// </summary>
public sealed class LaunchAtLoginController
{
    private readonly IStartupRegistry _registry;
    private readonly string? _launcherPath;

    public LaunchAtLoginController(IStartupRegistry registry, string? launcherPath)
    {
        _registry = registry;
        _launcherPath = launcherPath;
        Status = Read();
    }

    public LaunchAtLoginStatus Status { get; private set; }

    /// <summary>最近一次开关失败的原因（Mac 的 <c>errorMessage</c>）。</summary>
    public string? ErrorMessage { get; private set; }

    public bool IsOn => Status == LaunchAtLoginStatus.Enabled;

    public bool IsAvailable => Status != LaunchAtLoginStatus.Unavailable;

    /// <summary>要写进 <c>Run\Kanjo</c> 的命令：安装根目录下 <c>current</c> 里的主程序。Velopack 更新只换 current 里的内容，这个路径不变。</summary>
    public string? Command => _launcherPath is null ? null : LaunchCommand(_launcherPath);

    /// <summary>由安装根目录里 <c>Update.exe</c> 的路径得出 Run 项的命令；路径加引号（可能有空格）。</summary>
    public static string LaunchCommand(string updateExePath) =>
        $"\"{updateExePath[..^StartupLauncher.UpdateExeName.Length]}current\\{ExecutableName}\"";

    /// <summary>主程序文件名（<c>AssemblyName</c> 是 Kanjo，安装后在 current 目录里）。</summary>
    public const string ExecutableName = "Kanjo.exe";

    /// <summary>设置页进入时调用（Mac 的 <c>onAppear</c>）：状态变了或已开启才清掉旧错误。</summary>
    public void Refresh()
    {
        var updated = Read();
        if (updated != Status || updated == LaunchAtLoginStatus.Enabled) ErrorMessage = null;
        Status = updated;
    }

    public void SetEnabled(bool enabled)
    {
        if (!IsAvailable) return;
        ErrorMessage = null;
        try
        {
            if (enabled)
            {
                _registry.DeleteApproval();
                _registry.WriteRunValue(Command!);
            }
            else
            {
                _registry.DeleteRunValue();
                _registry.DeleteApproval();
            }
        }
        catch (Exception e)
        {
            // 失败时回读真实状态，让开关回到真实值，并说明原因（例如组策略禁止写注册表）。
            ErrorMessage = e.Message;
        }
        Status = Read();
    }

    private LaunchAtLoginStatus Read()
    {
        if (_launcherPath is null) return LaunchAtLoginStatus.Unavailable;
        var value = _registry.ReadRunValue();
        if (value is not { Length: > 0 }) return LaunchAtLoginStatus.Disabled;
        return _registry.ReadApproval() == false ? LaunchAtLoginStatus.Disabled : LaunchAtLoginStatus.Enabled;
    }
}

/// <summary>
/// 找到 Velopack 安装根目录里的 <c>Update.exe</c>（稳定路径，跨版本不变）。
/// 安装版的布局：<c>%LOCALAPPDATA%\KanjoApp\Update.exe</c> 和 <c>%LOCALAPPDATA%\KanjoApp\current\Kanjo.exe</c>；
/// 更新只替换 current 下面的内容，根目录的 Update.exe 不动。它在不在用来判断是不是安装版。
/// </summary>
public static class StartupLauncher
{
    public const string UpdateExeName = "Update.exe";

    /// <param name="appDirectory">当前程序所在目录（安装版是 …\KanjoApp\current）。</param>
    /// <param name="fileExists">测试注入；默认查磁盘。</param>
    /// <returns>Update.exe 的完整路径；找不到（不是安装版）就是 null。</returns>
    public static string? Find(string? appDirectory, Func<string, bool>? fileExists = null)
    {
        if (string.IsNullOrWhiteSpace(appDirectory)) return null;
        var trimmed = appDirectory.TrimEnd('\\', '/');
        var root = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(root)) return null;
        var candidate = Path.Combine(root, UpdateExeName);
        return (fileExists ?? File.Exists)(candidate) ? candidate : null;
    }
}

/// <summary>
/// 生产用的注册表实现：<c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> 和它旁边的
/// <c>Explorer\StartupApproved\Run</c>（任务管理器「启动」页的开关就存在那里）。
/// </summary>
public sealed class RegistryStartupStore : IStartupRegistry
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public string? ReadRunValue()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(WindowsStartup.ValueName) as string;
        }
        catch (Exception)
        {
            // 组策略可能禁止读这个键：当作没有。
            return null;
        }
    }

    public void WriteRunValue(string command)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        key.SetValue(WindowsStartup.ValueName, command, RegistryValueKind.String);
    }

    public void DeleteRunValue()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(WindowsStartup.ValueName, throwOnMissingValue: false);
    }

    public bool? ReadApproval()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: false);
            return ParseApproval(key?.GetValue(WindowsStartup.ValueName) as byte[]);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void DeleteApproval()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: true);
            key?.DeleteValue(WindowsStartup.ValueName, throwOnMissingValue: false);
        }
        catch (Exception)
        {
            // 删不掉只是停用记录还在，不影响写入 Run 项；让开关继续工作。
        }
    }

    /// <summary>
    /// StartupApproved 的第一个字节：奇数（0x03）= 被停用，偶数（0x02、0x06）= 启用。
    /// 没有数据就是 null（没有记录）。
    /// </summary>
    public static bool? ParseApproval(byte[]? data)
    {
        if (data is not { Length: > 0 }) return null;
        return (data[0] & 1) == 0;
    }
}
