using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

public sealed class CustomCliCommandTests : KanjoTestCase
{
    [Fact]
    public void TestCommandStoredBeforeTheUpgradeIsNotRun()
    {
        var dir = TempDir();
        new AppSettings(AppSettings.FilePathFor(dir, "upgrade")).Set(SettingsKeys.CliCommand, "python3 -m kanjo export");
        string[] args = ["--snapshot", "--defaults-suite", "upgrade", "--data", FixturePath];

        var services = AppServices.Create(args, dir, dir);
        Assert.Null(services.BuildRunner().Command);
        Assert.Equal("python3 -m kanjo export", services.Settings.GetString(SettingsKeys.CliCommandBeforeUpgrade));

        // 升级之后自己填的命令照常生效，下次启动也不会再挪走。
        services.Settings.Set(SettingsKeys.CliCommand, "my-kanjo export");
        Assert.Equal("my-kanjo export", AppServices.Create(args, dir, dir).BuildRunner().Command);
    }

    [Fact]
    public void TestCommandFieldIsSavedOnlyWhenTheUserLeavesIt()
    {
        OnUi(() =>
        {
            Settings.Set(SettingsKeys.SourceKind, "cli");
            Settings.Set(SettingsKeys.CliWorkingDirectory, TempDir());
            var services = new AppServices(Settings, ["--snapshot"], TempDir());
            var page = new SettingsPage(services, SettingsTab.Data.Anchor(), null, snapshot: false,
                onBack: () => { });
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);

            TextBox Box(string key)
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                return page.GetVisualDescendants().OfType<TextBox>()
                    .First(t => t.Tag is Ui.FieldTag tag && tag.Key == "field:" + key);
            }

            var command = Box(SettingsKeys.CliCommand);
            command.Focus();
            command.Text = "del C:\\Us";
            Dispatcher.UIThread.RunJobs();
            Assert.Null(Settings.GetString(SettingsKeys.CliCommand));

            // 后台刷新触发的重建：打了一半的内容留在框里，仍然不落盘。
            page.Rebuild();
            Assert.Equal("del C:\\Us", Box(SettingsKeys.CliCommand).Text);
            Assert.Null(Settings.GetString(SettingsKeys.CliCommand));

            Box(SettingsKeys.CliWorkingDirectory).Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("del C:\\Us", Settings.GetString(SettingsKeys.CliCommand));
        });
    }

    [Fact]
    public void TestExportInsideQuotesAcceptsOnlyValuesThatNeedNoQuoting()
    {
        const string command = "wsl bash -lc \"kanjo export\"";
        Assert.Equal("wsl bash -lc \"kanjo disk clean claude:scratch --yes\"",
            CustomCliCommand.Line(command, ["disk", "clean", "claude:scratch", "--yes"]));

        // 加引号会收掉外层引号，`&` 后面的内容就会被当成第二条命令。
        foreach (var value in new[] { "R&echo SECOND", "a|b", "my repo", "" })
        {
            var error = Assert.Throws<DataSourceError>(() =>
                CustomCliCommand.Line(command, ["publish-usage", "--repo", value]));
            Assert.Equal(DataSourceErrorKind.LaunchFailed, error.Kind);
        }
    }

    [Fact]
    public void TestAccountSwitchFallsBackToTheBundledCliWithoutExport()
    {
        // Mac：推导不出切换命令时用默认命令（返回 null = 走内置 Python）；清理类仍然报错，不能乱拼。
        Assert.Null(CustomCliCommand.Line("kanjo", ["agy-account", "switch", "a@x.com", "--json"]));
        Assert.Throws<DataSourceError>(() => CustomCliCommand.Line("kanjo", ["disk", "clean", "claude:scratch"]));
    }

    [Fact]
    public void TestExportOutsideQuotesStillQuotesValues()
    {
        // 前面的引号成对，或者被 ^ 转义（不开启引号）时，export 在引号外。
        foreach (var command in new[] { "\"C:\\Program Files\\k.exe\" export", "echo ^\" && kanjo export" })
        {
            var line = CustomCliCommand.Line(command, ["publish-usage", "--repo", "R&D"]);
            Assert.Contains(CustomCliCommand.Quote("R&D"), line, StringComparison.Ordinal);
        }
    }
}
