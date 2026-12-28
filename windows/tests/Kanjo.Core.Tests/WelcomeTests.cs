using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>欢迎窗口：什么时候弹、二维码的内容、各种状态下画什么。</summary>
public sealed class WelcomeTests : KanjoTestCase
{
    // MARK: - 什么时候弹

    [Fact]
    public void OnlyTheFirstLaunchOfANewUserShowsIt()
    {
        var settings = AppSettings.InMemory();
        Assert.True(WelcomeGate.TakeFirstLaunch(settings, hasPriorUse: false));
        Assert.False(WelcomeGate.TakeFirstLaunch(settings, hasPriorUse: false));
    }

    [Fact]
    public void ExistingUsersNeverSeeItOnTheirOwn()
    {
        var settings = AppSettings.InMemory();
        Assert.False(WelcomeGate.TakeFirstLaunch(settings, hasPriorUse: true));
        Assert.False(WelcomeGate.TakeFirstLaunch(settings, hasPriorUse: false));
    }

    [Fact]
    public void PriorUseIsASavedSettingOrAnExport()
    {
        var export = Path.Combine(TempDir(), LastExportCache.FileName);
        var settings = AppSettings.InMemory();
        Assert.False(WelcomeGate.HasPriorUse(settings, export));

        settings.Set(SettingsKeys.WelcomeShown, true);
        Assert.False(WelcomeGate.HasPriorUse(settings, export));

        File.WriteAllText(export, "{}");
        Assert.True(WelcomeGate.HasPriorUse(settings, export));

        File.Delete(export);
        settings.Set(SettingsKeys.Appearance, "light");
        Assert.True(WelcomeGate.HasPriorUse(settings, export));
    }

    [Fact]
    public void ThePreviewKeepsItsOwnSettings() =>
        Assert.Equal(AppSettings.PreviewSuiteName,
            AppSettings.SuiteName(["--welcome"], new Dictionary<string, string>()));

    // MARK: - 二维码

    [Fact]
    public void TheQrCodeSaysTheAppStoreAddress() =>
        Assert.Equal(WelcomeGate.IPhoneAppStoreUrl, ReadQr(WelcomeGate.IPhoneQrRows));

    /// <summary>读一张没有污损的版本 3 二维码：取掩码、按之字形取位、解出字节模式的文字。</summary>
    private static string ReadQr(IReadOnlyList<string> rows)
    {
        const int size = 29;
        Assert.Equal(size, rows.Count);
        Assert.All(rows, row => Assert.Equal(size, row.Length));
        bool Dark(int r, int c) => rows[r][c] == '#';

        // 格式信息的第 3~5 位是掩码，和固定图样 10101… 异或过。
        var mask = 0;
        for (var i = 2; i < 5; i++) mask = mask * 2 + ((Dark(8, i) ? 1 : 0) ^ (i % 2 == 0 ? 1 : 0));
        bool Flip(int r, int c) => mask switch
        {
            0 => (r + c) % 2 == 0,
            1 => r % 2 == 0,
            2 => c % 3 == 0,
            3 => (r + c) % 3 == 0,
            4 => (r / 2 + c / 3) % 2 == 0,
            5 => r * c % 2 + r * c % 3 == 0,
            6 => (r * c % 2 + r * c % 3) % 2 == 0,
            _ => ((r + c) % 2 + r * c % 3) % 2 == 0,
        };
        // 三个定位角（连同格式信息）、两条定时线、右下的校正图形不是数据。
        static bool Fixed(int r, int c) =>
            (r < 9 && (c < 9 || c >= size - 8)) || (r >= size - 8 && c < 9) ||
            r == 6 || c == 6 || (r is >= 20 and <= 24 && c is >= 20 and <= 24);

        var bits = new List<int>();
        var up = true;
        for (var right = size - 1; right > 0; right -= 2)
        {
            if (right == 6) right--;
            for (var i = 0; i < size; i++)
            {
                var r = up ? size - 1 - i : i;
                foreach (var c in new[] { right, right - 1 })
                {
                    if (!Fixed(r, c)) bits.Add(Dark(r, c) != Flip(r, c) ? 1 : 0);
                }
            }
            up = !up;
        }

        int Take(int start, int count) => bits.Skip(start).Take(count).Aggregate(0, (value, bit) => value * 2 + bit);
        Assert.Equal(0b0100, Take(0, 4)); // 字节模式
        var length = Take(4, 8);
        return Encoding.UTF8.GetString(Enumerable.Range(0, length).Select(i => (byte)Take(12 + 8 * i, 8)).ToArray());
    }

    // MARK: - 内容

    [Fact]
    public void ShowsTheTotalAndTheProjectsOnceTheReportIsIn()
    {
        OnUi(() =>
        {
            var services = NewServices(load: true);
            var window = TestWindows.ShowSizedToContent(new WelcomeView(services, () => { }));
            var texts = Texts(window);
            Assert.Contains(Fmt.Money(services.Report!.Totals.Cost, services.Report.Currency), texts);
            Assert.Contains(WindowsL10n.Tr("welcome.title"), texts);
            var mosaic = Assert.Single(window.GetVisualDescendants().OfType<MosaicView>());
            Assert.False(mosaic.IsHitTestVisible);
            Assert.Equal(L10n.Tr("welcome.usage.treemap_accessibility"), AutomationProperties.GetName(mosaic));
            // 没配 iCloud、也不是安装版：这两样都不出现。
            Assert.DoesNotContain(L10n.Tr("settings.login.toggle"), texts);
            Assert.Empty(window.GetVisualDescendants().OfType<AppStoreQrCode>());
        });
    }

    [Fact]
    public void ExplainsTheFirstScanUntilTheReportArrives()
    {
        OnUi(() =>
        {
            var services = NewServices(load: false);
            var window = TestWindows.ShowSizedToContent(new WelcomeView(services, () => { }));
            Assert.Contains(FirstScanHint.Explanation(), Texts(window));

            services.LoadQuietly();
            services.NotifyChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(FirstScanHint.Explanation(), Texts(window));
            Assert.Single(window.GetVisualDescendants().OfType<MosaicView>());
        });
    }

    [Fact]
    public void ThePhoneSectionTurnsOnTheSameSyncAsTheSettings()
    {
        OnUi(() =>
        {
            var services = NewServices(load: true);
            services.UseCloudSync(new CloudKitWebClient(new InMemoryCloudKitTokenStorage(), () => "test-token"),
                new WindowsUrlSchemeRegistrar(), _ => false);
            var opened = 0;
            services.ShowSyncSettings = () => opened++;
            var window = TestWindows.ShowSizedToContent(new WelcomeView(services, () => { }));
            Assert.Single(window.GetVisualDescendants().OfType<AppStoreQrCode>());
            Assert.DoesNotContain(WindowsL10n.Tr("settings.sync.sign_in"), Buttons(window).Select(b => b.Content));

            window.GetVisualDescendants().OfType<ToggleSwitch>().Single().IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(services.CloudSync.IsEnabled);
            Assert.True(services.Settings.Bool(SettingsKeys.CloudSyncEnabled, false));

            var signIn = Buttons(window).Single(b => (string?)b.Content == WindowsL10n.Tr("settings.sync.sign_in"));
            signIn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, opened);
        });
    }

    /// <summary>读取完成会重画：键盘焦点留在开关上，接着按 Enter 不能把窗口关掉。</summary>
    [Fact]
    public void KeyboardFocusStaysWhereItWasWhenTheUsageArrives()
    {
        OnUi(() =>
        {
            var services = NewServices(load: true);
            services.UseCloudSync(new CloudKitWebClient(new InMemoryCloudKitTokenStorage(), () => "test-token"),
                new WindowsUrlSchemeRegistrar(), _ => false);
            var window = new WelcomeWindow(services);
            window.Show();
            window.UpdateLayout();
            ToggleSwitch Sync() => window.GetVisualDescendants().OfType<ToggleSwitch>().First();
            var before = Sync();
            Assert.True(before.Focus(NavigationMethod.Tab));

            services.NotifyChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.NotSame(before, Sync());
            Assert.True(Sync().IsFocused);

            // 鼠标点过的不管：没有焦点框，Enter 照样是「完成」。
            window.FocusManager!.ClearFocus();
            services.NotifyChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Sync().IsFocused);
        });
    }

    [Fact]
    public void DoneClosesIt()
    {
        OnUi(() =>
        {
            var done = 0;
            var window = TestWindows.ShowSizedToContent(new WelcomeView(NewServices(load: true), () => done++));
            Buttons(window).Single(b => (string?)b.Content == L10n.Tr("common.done"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, done);
        });
    }

    /// <summary>设置里的按钮打开的是程序自己的窗口：用例收尾也得关掉它，不然会拖垮后面的用例。</summary>
    [Fact]
    public void TheSettingsButtonOpensItOnceAndTheTestCleanupClosesIt()
    {
        OnUi(() =>
        {
            var page = new SettingsPage(NewServices(load: true), null, null, snapshot: false, onBack: () => { });
            var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
            window.UpdateLayout();
            var button = page.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == L10n.Tr("welcome.show_button"));
            for (var i = 0; i < 2; i++)
            {
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, TestWindows.OpenCount);
            }
            TestWindows.CloseAll();
            Assert.Equal(0, TestWindows.OpenCount);
        });
    }

    private AppServices NewServices(bool load)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir());
        if (load) services.LoadQuietly();
        return services;
    }

    private static IEnumerable<Button> Buttons(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Where(b => b is not ToggleSwitch);

    private static List<string?> Texts(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
}
