using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 「Open in Terminal」：项目路径只能当工作目录传，不能拼进 PowerShell 脚本或 wt 的命令行。
/// 「Show in Explorer」：路径始终带引号。
/// </summary>
public sealed class ProjectActionsTerminalTests : KanjoTestCase
{
    [Theory]
    [InlineData(@"C:\p\x’;Start-Process calc;’")]
    [InlineData(@"C:\p\Bob’s app")]
    [InlineData(@"C:\src\notes;calc")]
    [InlineData(@"C:\p\it's")]
    public void TestPathIsPassedAsWorkingDirectoryOnly(string path)
    {
        foreach (var hasWindowsTerminal in new[] { true, false })
        {
            var command = ProjectActions.TerminalCommand(path, hasWindowsTerminal);
            Assert.Equal(hasWindowsTerminal ? "wt.exe" : "powershell.exe", command.File);
            Assert.Equal(path, command.WorkingDirectory);
            Assert.DoesNotContain(command.Arguments, arg => arg.Contains(path, StringComparison.Ordinal));
            Assert.DoesNotContain(command.Arguments, arg => arg.Contains(';'));
            Assert.DoesNotContain("-Command", command.Arguments);
        }
    }

    [Fact]
    public void TestPowerShellFallbackOpensItsOwnVisibleWindow()
    {
        // 本程序没有控制台：CreateNoWindow 起的 PowerShell 是看不见的。
        var start = ProjectActions.StartInfo(ProjectActions.TerminalCommand(@"C:\p\app", false));
        Assert.True(start.UseShellExecute);
        Assert.False(start.CreateNoWindow);
        Assert.Equal(@"C:\p\app", start.WorkingDirectory);
        Assert.Equal(["-NoExit"], start.ArgumentList);
        if (OperatingSystem.IsWindows())
        {
            // ShellExecute 会先在工作目录里找文件名，所以必须是全路径。
            Assert.True(Path.IsPathFullyQualified(start.FileName), start.FileName);
        }

        var terminal = ProjectActions.StartInfo(ProjectActions.TerminalCommand(@"C:\p\app", true));
        Assert.False(terminal.UseShellExecute);
    }

    /// <summary>资源管理器用逗号拆参数：没有空格的 <c>one,two</c> 也要带引号。</summary>
    [Theory]
    [InlineData(@"C:\src\one,two")]
    [InlineData(@"C:\src\my app, old")]
    [InlineData(@"C:\src\app")]
    public void TestExplorerGetsTheWholePathInQuotes(string path)
    {
        var start = ProjectActions.StartInfo(ProjectActions.ExplorerCommand(path));
        Assert.Equal("explorer.exe", start.FileName);
        Assert.Equal($"/select,\"{path}\"", start.Arguments);
        Assert.Empty(start.ArgumentList);
    }

    [Fact]
    public void TestOpenInTerminalLaunchesInProjectDirectory()
    {
        var launched = new List<ProjectActions.LaunchRequest>();
        ProjectActions.LaunchRequestOverride = launched.Add;
        try
        {
            ProjectActions.OpenInTerminal(@"C:\p\a;b");
        }
        finally
        {
            ProjectActions.LaunchRequestOverride = null;
        }
        var request = Assert.Single(launched);
        Assert.Equal(@"C:\p\a;b", request.WorkingDirectory);
        Assert.DoesNotContain(request.Arguments, arg => arg.Contains(@"C:\p\a;b", StringComparison.Ordinal));
    }
}
