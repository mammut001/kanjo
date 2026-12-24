namespace Kanjo.Core;

/// <summary>
/// 「登录时打开」在 Run 键里用的值名（<c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Kanjo</c>），
/// 以及卸载时的清理。开关本身的逻辑在 <see cref="LaunchAtLoginController"/>，注册表读写在 <see cref="RegistryStartupStore"/>。
///
/// 默认关：只有用户在设置里打开（或在任务管理器「启动」里打开）才会有这一项。
/// Velopack 的卸载钩子调用 <see cref="RemoveRunEntry"/>，保证卸载后不留下指向已删除目录的 Run 项
/// （那会让登录时报错）。
/// </summary>
public static class WindowsStartup
{
    /// <summary>值和键名都用 Kanjo（和安装包的产品名一致）。</summary>
    public const string ValueName = "Kanjo";

    /// <summary>当前是否登记了登录时启动（测试 / 文档用）。</summary>
    public static bool IsRegistered() => new RegistryStartupStore().ReadRunValue() is { Length: > 0 };

    /// <summary>
    /// 删掉 <c>Run\Kanjo</c>（没有就什么都不做，返回 false）。Velopack 的卸载钩子会调用它；
    /// 用户数据目录不在这里处理，卸载时原样保留。
    /// </summary>
    public static bool RemoveRunEntry()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var store = new RegistryStartupStore();
            var existed = store.ReadRunValue() is not null;
            store.DeleteRunValue();
            return existed;
        }
        catch (Exception)
        {
            // 删不掉也不该让卸载失败。
            return false;
        }
    }
}
