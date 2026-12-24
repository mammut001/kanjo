using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kanjo.App;
using Kanjo.App.Views;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 设置 → Sync → iCloud sync 一节，以及刷新成功后的上传挂钩。CloudKit、注册表、浏览器、导出全是假的。
/// </summary>
public sealed class CloudSyncSettingsUiTests : KanjoTestCase
{
    private sealed class FakeRegistrar : IUrlSchemeRegistrar
    {
        public int Registrations { get; private set; }

        public bool Register(string scheme, string executablePath)
        {
            Registrations++;
            return true;
        }

        public bool Unregister(string scheme) => true;
    }

    private const string Code = "ba7816";

    private readonly FakeCloudKit _server = new();
    private readonly InMemoryCloudKitTokenStorage _tokens = new();
    private readonly FakeRegistrar _registrar = new();
    private readonly List<Uri> _opened = [];
    private int _exports;

    private AppServices NewServices(string? apiToken = FakeCloudKit.ApiToken)
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingsKeys.AppLanguage, "en");
        L10n.Store = settings;
        L10n.ResetCache();
        var services = new AppServices(settings, ["--snapshot", "--data", FixturePath], TempDir());
        if (apiToken is not null)
        {
            services.UseCloudSync(new CloudKitWebClient(_tokens, () => apiToken, _server), _registrar, url =>
            {
                _opened.Add(url);
                return true;
            }, _ =>
            {
                Interlocked.Increment(ref _exports);
                return FakeCloudKit.Gzip(File.ReadAllText(FixturePath));
            }, executablePath: @"C:\fake\Kanjo.exe");
        }
        services.LoadQuietly();
        return services;
    }

    private static void LayOut(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static (SettingsPage Page, Window Window) Open(AppServices services)
    {
        var page = new SettingsPage(services, SettingsTab.Sync.Anchor(), null, snapshot: false, onBack: () => { });
        var window = TestWindows.Show(page, Metrics.PanelWidth, Metrics.PanelHeight);
        LayOut(window);
        return (page, window);
    }

    private static bool Shows(Visual page, string text) =>
        page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text);

    private static Button? FindButton(Visual page, string label) =>
        page.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Content, label));

    private static void Click(Visual page, string label)
    {
        var button = FindButton(page, label);
        Assert.True(button is not null, $"no button: {label}");
        button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>第一个开关就是「Sync to iCloud」（iCloud 一节在同步页最上面）。</summary>
    private static ToggleSwitch EnableToggle(Visual page) =>
        page.GetVisualDescendants().OfType<ToggleSwitch>().First();

    /// <summary>后台任务做完为止，期间照常处理 UI 消息。</summary>
    private static void WaitFor(Window window, Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            Thread.Sleep(10);
            Dispatcher.UIThread.RunJobs();
        }
        LayOut(window);
    }

    [Fact]
    public void WithoutAnApiTokenOnlyTheNoteIsShown()
    {
        OnUi(() =>
        {
            // 构造函数自带的空壳就是「没配 token」。
            var services = NewServices(apiToken: null);
            var (page, _) = Open(services);

            // 分组标题是全大写显示的。
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(),
                t => string.Equals(t.Text, L10n.Tr("settings.section.icloud"), StringComparison.OrdinalIgnoreCase));
            Assert.True(Shows(page, WindowsL10n.Tr("settings.sync.status.not_configured")));
            Assert.False(Shows(page, L10n.Tr("settings.sync.enable")));
            Assert.Null(FindButton(page, WindowsL10n.Tr("settings.sync.sign_in")));
        });
    }

    [Fact]
    public void SignInThenConfirmThenTheSnapshotIsUploaded()
    {
        OnUi(() =>
        {
            var services = NewServices();
            var (page, window) = Open(services);

            Assert.True(Shows(page, L10n.Tr("settings.sync.enable")));
            Assert.False(Shows(page, L10n.Tr("settings.sync.hide_names")));
            Assert.True(Shows(page, L10n.Tr("settings.sync.status.off")));
            Assert.True(Shows(page, L10n.Tr("settings.sync.note")));
            Assert.Null(FindButton(page, WindowsL10n.Tr("settings.sync.sign_in")));

            EnableToggle(page).IsChecked = true;
            LayOut(window);
            Assert.True(Shows(page, L10n.Tr("settings.sync.hide_names")));
            Assert.True(Shows(page, L10n.Tr("settings.sync.status.waiting")));
            // 开关本身不写注册表、不开浏览器。
            Assert.Equal(0, _registrar.Registrations);

            Click(page, WindowsL10n.Tr("settings.sync.sign_in"));
            WaitFor(window, () => _opened.Count == 1);
            Assert.Equal(1, _registrar.Registrations);
            Assert.True(Shows(page, WindowsL10n.Tr("settings.sync.sign_in_pending")));

            var callback = CloudSignInCallback.Url + "?ckWebAuthToken=" + Uri.EscapeDataString(_server.Token);
            var handled = services.CloudSignIn.HandleCallbackAsync(callback);
            WaitFor(window, () => handled.IsCompleted);
            Assert.True(handled.Result);
            WaitFor(window, () => FindButton(page, WindowsL10n.Tr("settings.sync.confirm")) is not null);
            Assert.True(Shows(page, L10n.Tr("sync.account_code", Code)));
            Assert.True(Shows(page, WindowsL10n.Tr("settings.sync.confirm_prompt")));
            Assert.Empty(_server.Modifies);
            Assert.Equal(0, _exports);

            Click(page, WindowsL10n.Tr("settings.sync.confirm"));
            WaitFor(window, () => services.CloudSync.Status.State == CloudSyncState.Uploaded);
            Assert.Single(_server.Modifies);
            Assert.Null(FindButton(page, WindowsL10n.Tr("settings.sync.confirm")));

            Click(page, WindowsL10n.Tr("settings.sync.sign_out"));
            LayOut(window);
            Assert.Null(_tokens.LoadToken());
            Assert.NotNull(FindButton(page, WindowsL10n.Tr("settings.sync.sign_in")));
        });
    }

    [Fact]
    public async Task ARefreshUploadsOnlyOnceTheAccountIsConfirmed()
    {
        var services = NewServices();
        services.Settings.Set(SettingsKeys.CloudSyncEnabled, true);
        _tokens.SaveToken(_server.Token);

        await services.SyncToCloudAsync(services.Report!);
        Assert.Equal(0, _exports);
        Assert.True(services.CloudSync.ConfirmAccount(Code));

        // 走真正的刷新：成功之后自己上传。
        services.Refresh();
        for (var i = 0; i < 2000 && _server.Modifies.Count == 0; i++) await Task.Delay(10);

        Assert.Single(_server.Modifies);
        Assert.Equal(1, _exports);
    }
}
