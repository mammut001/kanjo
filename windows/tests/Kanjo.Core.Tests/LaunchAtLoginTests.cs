using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 「登录时打开」：默认关、开关写 Run 项（current 里的主程序）、任务管理器里停用就显示为关、失败要说明原因。
/// 注册表全是内存里的假实现；这里绝不写真的 <c>HKCU\...\Run</c>。
/// </summary>
public sealed class LaunchAtLoginTests : KanjoTestCase
{
    private const string Launcher = @"C:\Users\Test\AppData\Local\KanjoApp\Update.exe";

    private sealed class FakeStartupRegistry : IStartupRegistry
    {
        public string? RunValue { get; set; }
        public bool? Approval { get; set; }
        public Exception? WriteError { get; set; }
        public List<string> Log { get; } = [];

        public string? ReadRunValue() => RunValue;

        public void WriteRunValue(string command)
        {
            Log.Add("write");
            if (WriteError is not null) throw WriteError;
            RunValue = command;
        }

        public void DeleteRunValue()
        {
            Log.Add("delete-run");
            RunValue = null;
        }

        public bool? ReadApproval() => Approval;

        public void DeleteApproval()
        {
            Log.Add("delete-approval");
            Approval = null;
        }
    }

    [Fact]
    public void OffByDefaultWhenInstalledAndNothingRegistered()
    {
        var registry = new FakeStartupRegistry();
        var login = new LaunchAtLoginController(registry, Launcher);

        Assert.True(login.IsAvailable);
        Assert.False(login.IsOn);
        Assert.Equal(LaunchAtLoginStatus.Disabled, login.Status);
        Assert.Empty(registry.Log);
    }

    [Fact]
    public void UnavailableWithoutLauncherAndNeverWrites()
    {
        // 开发运行、解压运行、便携版：没有 Update.exe，这一行不显示。
        var registry = new FakeStartupRegistry();
        var login = new LaunchAtLoginController(registry, null);

        Assert.False(login.IsAvailable);
        login.SetEnabled(true);

        Assert.Equal(LaunchAtLoginStatus.Unavailable, login.Status);
        Assert.Empty(registry.Log);
        Assert.Null(registry.RunValue);
    }

    [Fact]
    public void EnableWritesQuotedStableLauncherAndSelfHeals()
    {
        var registry = new FakeStartupRegistry();
        var login = new LaunchAtLoginController(registry, Launcher);

        login.SetEnabled(true);

        Assert.True(login.IsOn);
        Assert.Null(login.ErrorMessage);
        Assert.Equal(@"""C:\Users\Test\AppData\Local\KanjoApp\current\Kanjo.exe""", registry.RunValue);
        // 写之前先清掉任务管理器里的停用记录，否则开了也像关着。
        Assert.Equal(["delete-approval", "write"], registry.Log);
    }

    [Fact]
    public void LaunchCommandQuotesPathsWithSpaces()
    {
        var command = LaunchAtLoginController.LaunchCommand(@"C:\Users\Some One\AppData\Local\KanjoApp\Update.exe");

        Assert.Equal("\"C:\\Users\\Some One\\AppData\\Local\\KanjoApp\\current\\Kanjo.exe\"", command);
    }

    [Fact]
    public void DisableRemovesRunValue()
    {
        var registry = new FakeStartupRegistry { RunValue = "old" };
        var login = new LaunchAtLoginController(registry, Launcher);
        Assert.True(login.IsOn);

        login.SetEnabled(false);

        Assert.False(login.IsOn);
        Assert.Null(registry.RunValue);
    }

    [Fact]
    public void DisabledInTaskManagerShowsOffAndEnablingClearsIt()
    {
        var registry = new FakeStartupRegistry { RunValue = "cmd", Approval = false };
        var login = new LaunchAtLoginController(registry, Launcher);

        Assert.Equal(LaunchAtLoginStatus.Disabled, login.Status);
        Assert.False(login.IsOn);

        login.SetEnabled(true);

        Assert.True(login.IsOn);
        Assert.Null(registry.Approval);
    }

    [Fact]
    public void RefreshPicksUpExternalChanges()
    {
        var registry = new FakeStartupRegistry();
        var login = new LaunchAtLoginController(registry, Launcher);
        Assert.False(login.IsOn);

        // 用户在任务管理器里开了，或删了 Run 项：下次进设置页要看到真实状态。
        registry.RunValue = "x";
        login.Refresh();
        Assert.True(login.IsOn);

        registry.RunValue = null;
        login.Refresh();
        Assert.False(login.IsOn);
    }

    [Fact]
    public void WriteFailureShowsReasonAndKeepsRealState()
    {
        var registry = new FakeStartupRegistry { WriteError = new UnauthorizedAccessException("policy blocks Run") };
        var login = new LaunchAtLoginController(registry, Launcher);

        login.SetEnabled(true);

        Assert.False(login.IsOn);
        Assert.Equal("policy blocks Run", login.ErrorMessage);

        // 下次成功操作（或状态变化后的刷新）清掉旧错误。
        registry.WriteError = null;
        login.SetEnabled(true);
        Assert.True(login.IsOn);
        Assert.Null(login.ErrorMessage);
    }

    [Fact]
    public void DisableSkipsNothingAndRemovesBothRecords()
    {
        var registry = new FakeStartupRegistry { RunValue = "x", Approval = true };
        var login = new LaunchAtLoginController(registry, Launcher);

        login.SetEnabled(false);

        Assert.Equal(["delete-run", "delete-approval"], registry.Log);
        Assert.Null(registry.RunValue);
        Assert.Null(registry.Approval);
    }

    [Theory]
    [InlineData(new byte[] { 0x02, 0, 0 }, true)]
    [InlineData(new byte[] { 0x06, 0, 0 }, true)]
    [InlineData(new byte[] { 0x03, 0, 0 }, false)]
    [InlineData(new byte[] { 0x03 }, false)]
    public void ApprovalFlagParsesStartupApprovedBytes(byte[] data, bool expected)
    {
        Assert.Equal(expected, RegistryStartupStore.ParseApproval(data));
    }

    [Fact]
    public void MissingApprovalDataMeansNoRecord()
    {
        Assert.Null(RegistryStartupStore.ParseApproval(null));
        Assert.Null(RegistryStartupStore.ParseApproval([]));
    }

    [Fact]
    public void FindsUpdateExeOneLevelAboveCurrentDirectory()
    {
        // Velopack 安装布局：…\KanjoApp\Update.exe 与 …\KanjoApp\current\Kanjo.exe。
        var expected = @"C:\Users\Test\AppData\Local\KanjoApp\Update.exe";
        var found = StartupLauncher.Find(@"C:\Users\Test\AppData\Local\KanjoApp\current\",
            path => path == expected);

        Assert.Equal(expected, found);
    }

    [Fact]
    public void NoLauncherWhenUpdateExeIsMissing()
    {
        Assert.Null(StartupLauncher.Find(@"C:\dev\kanjo\windows\bin\Debug", _ => false));
        Assert.Null(StartupLauncher.Find(null, _ => true));
        Assert.Null(StartupLauncher.Find("", _ => true));
    }

    [Fact]
    public void UninstallUsesTheSameValueName()
    {
        Assert.Equal("Kanjo", WindowsStartup.ValueName);
    }
}
