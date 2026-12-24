using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 「登录 iCloud」：回调只在用户发起的那一次、有效期内认一次；单实例通道转发回调。
/// 注册表、浏览器、CloudKit 全是假的。
/// </summary>
public sealed class CloudSignInTests : KanjoTestCase
{
    private const string Executable = @"C:\fake\KanjoApp\current\Kanjo.exe";

    private sealed class FakeRegistrar : IUrlSchemeRegistrar
    {
        public bool Succeeds { get; set; } = true;
        public List<(string Scheme, string Executable)> Registered { get; } = [];

        public bool Register(string scheme, string executablePath)
        {
            Registered.Add((scheme, executablePath));
            return Succeeds;
        }

        public bool Unregister(string scheme) => true;
    }

    private readonly FakeCloudKit _server = new();
    private readonly InMemoryCloudKitTokenStorage _tokens = new();
    private readonly FakeRegistrar _registrar = new();
    private readonly List<Uri> _opened = [];
    private bool _browserWorks = true;
    private DateTimeOffset _now = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
    private CloudSyncStore _store = null!;

    private CloudSignIn Make(string? apiToken = FakeCloudKit.ApiToken, string executable = Executable,
        bool isPreview = false, HttpMessageHandler? handler = null)
    {
        Settings.Set(SettingsKeys.CloudSyncEnabled, true);
        _store = new CloudSyncStore(Settings, new CloudKitWebClient(_tokens, () => apiToken, handler ?? _server),
            _ => throw new InvalidOperationException("nothing may be exported"), isPreview, () => _now);
        return new CloudSignIn(_store, _registrar, url =>
        {
            _opened.Add(url);
            return _browserWorks;
        }, executable, () => _now);
    }

    /// <summary>Apple 跳回来的地址：假服务器只认它当前的那个令牌。</summary>
    private string Callback(string? token = null) =>
        CloudSignInCallback.Url + "?ckWebAuthToken=" + Uri.EscapeDataString(token ?? _server.Token);

    [Fact]
    public async Task StartRegistersTheLinkThenOpensApplesPage()
    {
        using var signIn = Make();

        await signIn.StartAsync();

        Assert.Equal([(CloudSignInCallback.Scheme, Executable)], _registrar.Registered);
        Assert.Equal("https://idmsa.apple.example.test/sign-in?x=1", Assert.Single(_opened).AbsoluteUri);
        Assert.True(signIn.IsPending);
        Assert.Null(signIn.Problem);
        // 要登录页时只带 API token。
        Assert.Null(Assert.Single(_server.Requests).Query("ckWebAuthToken"));
        Assert.Null(_tokens.LoadToken());
    }

    [Fact]
    public async Task ACallbackNobodyAskedForIsIgnored()
    {
        using var signIn = Make();
        var accepted = false;

        Assert.False(await signIn.HandleCallbackAsync(Callback("planted"), () => accepted = true));

        Assert.False(accepted);
        Assert.Null(_tokens.LoadToken());
        Assert.Empty(_server.Requests);
        Assert.Empty(_registrar.Registered);
    }

    [Fact]
    public async Task ThePendingCallbackIsAcceptedOnce()
    {
        using var signIn = Make();
        await signIn.StartAsync();
        var sent = _server.Token;
        var accepted = false;

        Assert.True(await signIn.HandleCallbackAsync(Callback(), () => accepted = true));

        Assert.True(accepted);
        Assert.False(signIn.IsPending);
        Assert.Equal("ba7816", _store.AccountCode);
        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, _store.Status);
        // 回调里的令牌马上用掉换了新的。
        Assert.NotEqual(sent, _tokens.LoadToken());
        Assert.NotNull(_tokens.LoadToken());
        Assert.Empty(_server.Modifies);

        // 同一个回调又送来一次：什么都不变。
        var stored = _tokens.LoadToken();
        Assert.False(await signIn.HandleCallbackAsync(Callback(sent)));
        Assert.Equal(stored, _tokens.LoadToken());
        Assert.Null(signIn.Problem);
    }

    [Fact]
    public async Task ASecondDifferentCallbackBeforeConfirmingSignsOut()
    {
        using var signIn = Make();
        await signIn.StartAsync();
        // 网页抢先塞进一个（假服务器认它当前的令牌，相当于别人账户的有效令牌）。
        var planted = _server.Token;
        Assert.True(await signIn.HandleCallbackAsync(Callback(planted)));
        var shown = 0;

        // 用户自己的那个随后才到。
        Assert.False(await signIn.HandleCallbackAsync(Callback("genuine"), () => shown++));

        Assert.Equal(1, shown);
        Assert.Null(_tokens.LoadToken());
        Assert.Null(_store.AccountCode);
        Assert.False(_store.ConfirmAccount("ba7816"));
        Assert.Equal(CloudSyncStatus.Waiting, _store.Status);
        Assert.Equal(CloudSignInFailure.Conflict, signIn.Problem?.Failure);
        Assert.False(signIn.IsPending);
        // 没有在等的登录了：再来什么都不认。
        Assert.False(await signIn.HandleCallbackAsync(Callback("third")));
        Assert.Null(_tokens.LoadToken());

        // 重新点登录：正常走。
        await signIn.StartAsync();
        Assert.Null(signIn.Problem);
        Assert.True(await signIn.HandleCallbackAsync(Callback()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASecondCallbackAfterConfirmingOrSigningOutIsIgnored(bool confirm)
    {
        using var signIn = Make();
        await signIn.StartAsync();
        Assert.True(await signIn.HandleCallbackAsync(Callback()));
        if (confirm)
        {
            Assert.True(_store.ConfirmAccount("ba7816"));
        }
        else
        {
            // 设置页的「退出」：先停下登录，再退出。
            signIn.Cancel();
            _store.SignOut();
        }
        var stored = _tokens.LoadToken();

        Assert.False(await signIn.HandleCallbackAsync(Callback("late")));

        Assert.Equal(stored, _tokens.LoadToken());
        Assert.Equal(confirm, _store.HasConfirmedAccount);
        Assert.Null(signIn.Problem);
    }

    [Fact]
    public async Task AnExpiredSignInIgnoresTheCallback()
    {
        using var signIn = Make();
        await signIn.StartAsync();
        _now += CloudSignIn.Lifetime;

        Assert.False(signIn.IsPending);
        Assert.False(await signIn.HandleCallbackAsync(Callback()));
        Assert.Null(_tokens.LoadToken());
    }

    [Fact]
    public async Task ACancelledSignInIgnoresTheCallback()
    {
        using var signIn = Make();
        await signIn.StartAsync();

        signIn.Cancel();

        Assert.False(signIn.IsPending);
        Assert.False(await signIn.HandleCallbackAsync(Callback()));
        Assert.Null(_tokens.LoadToken());
    }

    [Fact]
    public async Task TurningSyncOffIgnoresTheCallback()
    {
        using var signIn = Make();
        await signIn.StartAsync();
        Settings.Set(SettingsKeys.CloudSyncEnabled, false);

        Assert.False(await signIn.HandleCallbackAsync(Callback()));
        Assert.Null(_tokens.LoadToken());
    }

    [Theory]
    [InlineData("https://cloudkit-sign-in?ckWebAuthToken=x")]
    [InlineData("cloudkit-icloud.com.lanshuagent.kanjo://other?ckWebAuthToken=x")]
    [InlineData("cloudkit-icloud.com.example://cloudkit-sign-in?ckWebAuthToken=x")]
    [InlineData("cloudkit-icloud.com.lanshuagent.kanjo://cloudkit-sign-in")]
    [InlineData("cloudkit-icloud.com.lanshuagent.kanjo://cloudkit-sign-in?ckWebAuthToken=")]
    [InlineData("cloudkit-icloud.com.lanshuagent.kanjo://cloudkit-sign-in?ckWebAuthToken=x --window")]
    [InlineData("not a url")]
    public async Task OtherLinksAreIgnoredAndDoNotUseUpTheSignIn(string url)
    {
        using var signIn = Make();
        await signIn.StartAsync();

        Assert.False(await signIn.HandleCallbackAsync(url));

        Assert.True(signIn.IsPending);
        Assert.Null(_tokens.LoadToken());
        Assert.True(await signIn.HandleCallbackAsync(Callback()));
    }

    [Fact]
    public async Task WithoutAnApiTokenNothingStarts()
    {
        using var signIn = Make(apiToken: null);

        await signIn.StartAsync();

        Assert.False(signIn.IsPending);
        Assert.Empty(_server.Requests);
        Assert.Empty(_registrar.Registered);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task PreviewRunsNeverSignIn()
    {
        using var signIn = Make(isPreview: true);

        await signIn.StartAsync();

        Assert.False(signIn.IsPending);
        Assert.Empty(_registrar.Registered);
        Assert.Empty(_opened);
    }

    [Theory]
    [InlineData(false, Executable)]
    [InlineData(true, @"C:\fake\dotnet\dotnet.exe")]
    public async Task WithoutACallbackLinkTheBrowserStaysClosed(bool registers, string executable)
    {
        _registrar.Succeeds = registers;
        using var signIn = Make(executable: executable);

        await signIn.StartAsync();

        Assert.Equal(CloudSignInFailure.Registration, signIn.Problem?.Failure);
        Assert.False(signIn.IsPending);
        Assert.Empty(_opened);
        Assert.False(await signIn.HandleCallbackAsync(Callback()));
    }

    [Fact]
    public async Task ABrowserThatDoesNotOpenLeavesNothingPending()
    {
        _browserWorks = false;
        using var signIn = Make();

        await signIn.StartAsync();

        Assert.Equal(CloudSignInFailure.Browser, signIn.Problem?.Failure);
        Assert.False(signIn.IsPending);
        Assert.False(await signIn.HandleCallbackAsync(Callback()));
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => throw new HttpRequestException("no route to host");
    }

    [Fact]
    public async Task AFailedRequestIsReportedAndCanBeRetried()
    {
        using var signIn = Make(handler: new Offline());

        await signIn.StartAsync();

        Assert.Equal(CloudSignInFailure.Request, signIn.Problem?.Failure);
        Assert.Contains("no route to host", signIn.Problem!.Detail);
        Assert.DoesNotContain(FakeCloudKit.ApiToken, signIn.Problem.Detail);
        Assert.False(signIn.IsPending);
        Assert.Empty(_registrar.Registered);
        Assert.Empty(_opened);

        signIn.Cancel();
        Assert.Null(signIn.Problem);
    }

    [Fact]
    public void ALaunchWithTheCallbackSwitchOnlyCarriesACallbackLink()
    {
        const string url = "cloudkit-icloud.com.lanshuagent.kanjo://cloudkit-sign-in?ckWebAuthToken=abc";

        Assert.True(CloudSignInCallback.IsCallbackLaunch([CloudSignInCallback.Argument, url], out var found));
        Assert.Equal(url, found);
        // 网页拼出来的多余参数不会被当成回调，也不会让进程去干别的。
        Assert.True(CloudSignInCallback.IsCallbackLaunch(
            [CloudSignInCallback.Argument, "x", "--snapshot", "out.png"], out found));
        Assert.Null(found);
        Assert.True(CloudSignInCallback.IsCallbackLaunch([CloudSignInCallback.Argument], out found));
        Assert.Null(found);
        Assert.False(CloudSignInCallback.IsCallbackLaunch(["--window"], out found));
        Assert.Null(found);
        Assert.Null(CloudSignInCallback.Parse(url + new string('a', 9000)));
    }

    [Fact]
    public void TheRegisteredCommandQuotesBothParts()
    {
        Assert.Equal("\"" + Executable + "\" --cloudkit-callback \"%1\"", WindowsUrlSchemeRegistrar.Command(Executable));
    }

    [Fact]
    public void TheCallbackTravelsAsOneLineAndNeverPrintsTheToken()
    {
        var message = SingleInstanceMessage.SignInCallback(Callback("secret+/="));

        Assert.Equal(message, SingleInstanceMessage.Parse(message.ToLine()));
        Assert.True(message.IsSignInCallback);
        Assert.False(message.IsActivate);
        Assert.DoesNotContain("secret", message.ToString());
        Assert.Equal(SingleInstanceMessage.Activate, SingleInstanceMessage.Parse("Activate\r\n"));
        Assert.Null(SingleInstanceMessage.Parse("SignInCallback"));
        Assert.Null(SingleInstanceMessage.Parse("Activate now"));
        Assert.Null(SingleInstanceMessage.Parse("SignInCallback a b"));
        Assert.Null(SingleInstanceMessage.Parse("1"));
        Assert.Null(SingleInstanceMessage.Parse("SignInCallback " + new string('a', 9000)));
    }

    [Fact]
    public void TheRunningInstanceReceivesTheCallbackOverTheRealPipe()
    {
        // 真的命名管道 + Mutex，名字每次随机；不碰注册表和网络。
        var name = $"kanjo-test-{Guid.NewGuid():N}";
        using var primary = new SingleInstanceCoordinator(new NamedPipeSingleInstanceTransport(), name);
        using var received = new ManualResetEventSlim();
        string? url = null;
        var activations = 0;
        primary.ActivateRequested += () => activations++;
        primary.SignInCallbackReceived += value =>
        {
            url = value;
            received.Set();
        };
        var sent = Callback("token+/=" + new string('x', 2000));

        using var relay = new NamedPipeSingleInstanceTransport();
        Assert.True(relay.Send(name, SingleInstanceMessage.SignInCallback(sent)));

        Assert.True(received.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(sent, url);
        Assert.Equal(0, activations);
    }
}
