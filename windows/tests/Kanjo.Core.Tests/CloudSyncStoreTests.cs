using System.Text.Json.Nodes;
using Xunit;

namespace Kanjo.Core.Tests;

public sealed class CloudSyncStoreTests : KanjoTestCase
{
    private DateTimeOffset _now = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
    /// <summary>每次导出都换 generated_at；<see cref="_cost"/> 才算内容。</summary>
    private int _exports;
    private double _cost = 1;
    private readonly List<bool> _hideFlags = [];
    private readonly FakeCloudKit _server = new();
    private InMemoryCloudKitTokenStorage _tokens = new();

    private byte[] Export(bool hideProjectNames)
    {
        lock (_hideFlags)
        {
            _hideFlags.Add(hideProjectNames);
            _exports++;
            var json = JsonNode.Parse(File.ReadAllText(FixturePath))!;
            json["generated_at"] = $"2026-11-17T12:00:{_exports:00}Z";
            json["totals"]!["cost"] = _cost;
            return FakeCloudKit.Gzip(json.ToJsonString());
        }
    }

    /// <summary>假服务器的用户记录名是 "abc"：SHA-256 开头 3 字节。</summary>
    private const string Code = "ba7816";

    private CloudSyncStore Make(bool enabled = true, bool signedIn = true, string? apiToken = FakeCloudKit.ApiToken,
        Func<bool, byte[]>? export = null, bool isPreview = false, bool confirmed = true)
    {
        Settings.Set(SettingsKeys.CloudSyncEnabled, enabled);
        if (signedIn && confirmed) Settings.Set(SettingsKeys.CloudSyncConfirmedAccount, Code);
        _tokens = new InMemoryCloudKitTokenStorage(signedIn ? _server.Token : null);
        var client = new CloudKitWebClient(_tokens, () => apiToken, _server);
        return new CloudSyncStore(Settings, client, export ?? Export, isPreview, () => _now, () => "test-pc");
    }

    private static UsageReport Report(double cost = 1)
    {
        var report = LoadFixture();
        return report with { Totals = report.Totals with { Cost = cost } };
    }

    [Fact]
    public async Task WithoutAnApiTokenNothingIsSentAndNoSignInIsOffered()
    {
        var store = Make(apiToken: null);

        store.SetEnabled(true);
        await store.ReportDidRefreshAsync(Report());
        await store.LoadAccountCodeAsync();
        store.CompleteSignIn("ignored");

        Assert.False(store.CanSignIn);
        Assert.False(store.IsSignedIn);
        Assert.Equal(CloudSyncState.Failed, store.Status.State);
        Assert.Equal(CloudSyncFailure.NotConfigured, store.Status.Failure);
        Assert.Equal(WindowsL10n.Tr("settings.sync.status.not_configured"), store.Status.Message);
        Assert.Empty(_server.Requests);
        Assert.Equal(0, _exports);
    }

    [Fact]
    public async Task OffByDefault()
    {
        var store = Make();
        Settings.Remove(SettingsKeys.CloudSyncEnabled);

        await store.ReportDidRefreshAsync(Report());

        Assert.False(store.IsEnabled);
        Assert.False(store.HideProjectNames);
        Assert.Equal(CloudSyncStatus.Off, store.Status);
        Assert.Empty(_server.Requests);
        Assert.Equal(0, _exports);
    }

    [Fact]
    public async Task SignedOutWaitsForICloud()
    {
        var store = Make(signedIn: false);

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncStatus.Waiting, store.Status);
        Assert.True(store.CanSignIn);
        Assert.Empty(_server.Requests);
        Assert.Equal(0, _exports);

        store.CompleteSignIn(_server.Token);
        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, store.Status);
        await store.ReportDidRefreshAsync(Report());
        Assert.True(store.ConfirmAccount(Code));
        await store.ReportDidRefreshAsync(Report());
        Assert.Equal(CloudSyncStatus.Uploaded(_now), store.Status);
    }

    [Fact]
    public async Task NothingIsExportedUntilTheAccountIsConfirmed()
    {
        var store = Make(confirmed: false);
        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, store.Status);
        Assert.True(store.NeedsConfirmation);

        await store.ReportDidRefreshAsync(Report());
        await store.ReportDidRefreshAsync(Report(2));

        // 只问过一次账户是谁。
        Assert.Equal("/database/1/iCloud.com.lanshuagent.kanjo/production/public/users/caller",
            Assert.Single(_server.Requests).Path);
        Assert.Equal(0, _exports);
        Assert.Equal(Code, store.AccountCode);
        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, store.Status);

        // 只认显示着的那个识别码。
        Assert.False(store.ConfirmAccount("000000"));
        Assert.True(store.NeedsConfirmation);
        Assert.True(store.ConfirmAccount(Code));
        Assert.False(store.NeedsConfirmation);
        Assert.Equal(CloudSyncStatus.Waiting, store.Status);

        await store.ReportDidRefreshAsync(Report());
        Assert.Equal(CloudSyncStatus.Uploaded(_now), store.Status);
        Assert.Single(_server.Modifies);
    }

    [Fact]
    public async Task ConfirmingNeedsAKnownAccountCode()
    {
        var store = Make(confirmed: false);
        _server.Fail = _ => new FakeCloudKit.Failure(500, "INTERNAL_ERROR");

        await store.LoadAccountCodeAsync();

        Assert.Null(store.AccountCode);
        Assert.False(store.ConfirmAccount(""));
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncConfirmedAccount));
        Assert.Equal(0, _exports);
    }

    [Fact]
    public async Task SigningInAgainAsksForConfirmationAgain()
    {
        var store = Make();
        await store.ReportDidRefreshAsync(Report());

        store.CompleteSignIn(_server.Token);
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncConfirmedAccount));
        _cost = 2;
        await store.ReportDidRefreshAsync(Report(2));

        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, store.Status);
        Assert.Single(_server.Modifies);
        Assert.Equal(1, _exports);
    }

    [Fact]
    public async Task AnotherAccountThanTheConfirmedOneIsNotUploadedTo()
    {
        var store = Make();
        Settings.Set(SettingsKeys.CloudSyncConfirmedAccount, "000000");

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, store.Status);
        Assert.True(store.NeedsConfirmation);
        Assert.Empty(_server.Modifies);
        Assert.Equal(0, _exports);
    }

    [Fact]
    public async Task SigningInDuringAnUploadStopsThatUpload()
    {
        var store = Make();
        _server.Fail = request =>
        {
            if (request.Path.EndsWith("private/assets/upload")) store.CompleteSignIn("other-account-token");
            return null;
        };

        await store.ReportDidRefreshAsync(Report());

        // 要上传地址之后就停了：快照和记录都没发，新令牌原样留着。
        Assert.DoesNotContain(_server.Requests, r => r.Uri.Host == FakeCloudKit.UploadHost);
        Assert.Empty(_server.Modifies);
        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, store.Status);
        Assert.Equal("other-account-token", _tokens.LoadToken());
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncLastUploadHash));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SigningOutOrInWhileTheRecordsAreSentKeepsTheNewStatus(bool signInAgain)
    {
        var store = Make();
        _server.Fail = request =>
        {
            if (!request.Path.EndsWith("records/modify")) return null;
            if (signInAgain) store.CompleteSignIn("other-account-token");
            else store.SignOut();
            return null;
        };

        await store.ReportDidRefreshAsync(Report());

        // 请求本身发出去了、也成功了，但不能在「登录 iCloud」旁边显示「刚刚上传」。
        Assert.Single(_server.Modifies);
        Assert.Equal(signInAgain ? CloudSyncStatus.AwaitingConfirmation : CloudSyncStatus.Waiting, store.Status);
        Assert.Null(Settings.GetDouble(SettingsKeys.CloudSyncLastUploadedAt));
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncLastUploadHash));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SigningOutWhileTheAccountIsReadKeepsWaiting(bool confirmed)
    {
        var store = Make(confirmed: confirmed);
        _server.Fail = request =>
        {
            store.SignOut();
            return null;
        };

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncStatus.Waiting, store.Status);
        Assert.Null(store.AccountCode);
        Assert.Equal(0, _exports);
    }

    [Theory]
    [InlineData(500, "INTERNAL_ERROR")]
    [InlineData(421, "AUTHENTICATION_REQUIRED")]
    public async Task AFailureFromAnEarlierSignInDoesNotReplaceTheStatus(int status, string code)
    {
        var store = Make();
        _server.Fail = request =>
        {
            if (!request.Path.EndsWith("private/assets/upload")) return null;
            store.CompleteSignIn("other-account-token");
            return new FakeCloudKit.Failure(status, code);
        };

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncStatus.AwaitingConfirmation, store.Status);
        Assert.Equal("other-account-token", _tokens.LoadToken());
    }

    [Fact]
    public async Task FirstUploadRecordsEverythingUnderTheMacKeys()
    {
        var store = Make();
        var changes = 0;
        store.Changed += () => changes++;
        Assert.Equal(CloudSyncStatus.Waiting, store.Status);

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncStatus.Uploaded(_now), store.Status);
        Assert.Equal(_now.ToUnixTimeSeconds(), Settings.GetDouble(SettingsKeys.CloudSyncLastUploadedAt));
        Assert.Equal(SyncFingerprint.Make(Report()), Settings.GetString(SettingsKeys.CloudSyncLastFingerprint));
        Assert.Matches("^[0-9a-f]{64}$", Settings.GetString(SettingsKeys.CloudSyncLastUploadHash)!);
        var deviceID = Settings.GetString(SettingsKeys.CloudSyncDeviceID)!;
        Assert.Equal(Guid.Parse(deviceID).ToString().ToUpperInvariant(), deviceID);
        // SHA-256("abc") 开头 3 字节。
        Assert.Equal("ba7816", store.AccountCode);
        Assert.True(changes >= 2);

        var operations = Assert.Single(_server.Modifies).Json["operations"]!.AsArray();
        Assert.Equal([deviceID, "latest"], operations.Select(o => (string)o!["record"]!["recordName"]!));
        var fields = operations[0]!["record"]!["fields"]!;
        Assert.Equal("test-pc", (string)fields["deviceName"]!["value"]!);
        Assert.Equal(Ts("2026-11-17T12:00:01Z").ToUnixTimeMilliseconds(), (long)fields["generatedAt"]!["value"]!);
        Assert.Equal([false], _hideFlags);

        // 下次启动：直接显示上次上传时间。
        var again = new CloudSyncStore(Settings,
            new CloudKitWebClient(_tokens, () => FakeCloudKit.ApiToken, _server), Export);
        Assert.Equal(CloudSyncStatus.Uploaded(_now), again.Status);
    }

    [Fact]
    public async Task ThrottlesForFifteenMinutesThenDedupesByContent()
    {
        var store = Make();
        await store.ReportDidRefreshAsync(Report());
        var uploadedAt = _now;
        var sent = _server.Requests.Count;

        _now = uploadedAt.AddMinutes(14);
        await store.ReportDidRefreshAsync(Report());
        Assert.Equal(1, _exports);

        // 满 15 分钟：重新导出，但内容没变（只有 generated_at 变了），不上传。
        _now = uploadedAt.AddMinutes(15);
        await store.ReportDidRefreshAsync(Report());
        Assert.Equal(2, _exports);
        Assert.Equal(sent, _server.Requests.Count);
        Assert.Equal(CloudSyncStatus.Uploaded(uploadedAt), store.Status);

        // 指纹变了：15 分钟内也导出；内容也变了就传。
        _cost = 2;
        _now = uploadedAt.AddMinutes(1);
        await store.ReportDidRefreshAsync(Report(2));
        Assert.Equal(3, _exports);
        Assert.Equal(2, _server.Modifies.Count);
        Assert.Equal(CloudSyncStatus.Uploaded(_now), store.Status);

        // 指纹变了但快照内容没变：只记下新指纹。
        await store.ReportDidRefreshAsync(Report(3));
        Assert.Equal(4, _exports);
        Assert.Equal(2, _server.Modifies.Count);
        Assert.Equal(SyncFingerprint.Make(Report(3)), Settings.GetString(SettingsKeys.CloudSyncLastFingerprint));
    }

    [Fact]
    public async Task ResetForcesAnUploadWithTheNewHideNamesChoice()
    {
        var store = Make();
        await store.ReportDidRefreshAsync(Report());

        Settings.Set(SettingsKeys.CloudSyncHideProjectNames, true);
        store.ResetUploadState();
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncLastUploadHash));
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncLastFingerprint));
        await store.ReportDidRefreshAsync(Report());

        Assert.Equal([false, true], _hideFlags);
        Assert.Equal(2, _server.Modifies.Count);
    }

    [Fact]
    public async Task ReportsArrivingDuringAnUploadAreCoalesced()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var store = Make(export: hide =>
        {
            var payload = Export(hide);
            if (_exports == 1)
            {
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            }
            return payload;
        });

        var first = store.ReportDidRefreshAsync(Report());
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        _cost = 3;
        Assert.True(store.ReportDidRefreshAsync(Report(2)).IsCompletedSuccessfully);
        Assert.True(store.ReportDidRefreshAsync(Report(3)).IsCompletedSuccessfully);
        release.Set();
        await first;

        Assert.Equal(2, _exports);
        Assert.Equal(SyncFingerprint.Make(Report(3)), Settings.GetString(SettingsKeys.CloudSyncLastFingerprint));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingSettingsDuringTheExportDropsThatPayload(bool disable)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var store = Make(export: hide =>
        {
            var payload = Export(hide);
            if (_exports == 1)
            {
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            }
            return payload;
        });

        var first = store.ReportDidRefreshAsync(Report());
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        if (disable)
        {
            Settings.Set(SettingsKeys.CloudSyncEnabled, false);
            store.SetEnabled(false);
        }
        else
        {
            Settings.Set(SettingsKeys.CloudSyncHideProjectNames, true);
            store.ResetUploadState();
        }
        release.Set();
        await first;

        // 带项目名的那份没有发出去。
        Assert.Empty(_server.Modifies);
        if (disable)
        {
            Assert.Equal(CloudSyncStatus.Off, store.Status);
            return;
        }
        await store.ReportDidRefreshAsync(Report());
        Assert.Equal([false, true], _hideFlags);
        Assert.Single(_server.Modifies);
    }

    /// <summary>关掉同步之后，正在跑的那一轮才失败：状态仍是关闭。</summary>
    [Fact]
    public async Task AFailureAfterTurningSyncOffStaysOff()
    {
        CloudSyncStore? store = null;
        store = Make(export: _ =>
        {
            Settings.Set(SettingsKeys.CloudSyncEnabled, false);
            store!.SetEnabled(false);
            throw new InvalidOperationException("export failed");
        });

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncStatus.Off, store.Status);
    }

    [Fact]
    public async Task QuotaShowsTheMacMessageAndRetriesOnTheNextRefresh()
    {
        var store = Make();
        _server.RecordError = "QUOTA_EXCEEDED";

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncFailure.QuotaExceeded, store.Status.Failure);
        Assert.Equal(L10n.Tr("settings.sync.status.quota_exceeded"), store.Status.Message);
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncLastUploadHash));
        Assert.Null(Settings.GetDouble(SettingsKeys.CloudSyncLastUploadedAt));

        _server.RecordError = null;
        await store.ReportDidRefreshAsync(Report());
        Assert.Equal(CloudSyncStatus.Uploaded(_now), store.Status);
    }

    [Theory]
    [InlineData(90.0, 90)]
    [InlineData(null, 300)]
    public async Task ThrottledSendsNothingUntilTheRetryTime(double? retryAfter, int wait)
    {
        var store = Make();
        _server.Fail = _ => new FakeCloudKit.Failure(429, "THROTTLED", retryAfter);

        await store.ReportDidRefreshAsync(Report());
        Assert.Equal(CloudSyncFailure.Throttled, store.Status.Failure);
        var sent = _server.Requests.Count;
        Assert.Equal(1, sent);
        Assert.Equal(0, _exports);

        _server.Fail = null;
        _now = _now.AddSeconds(wait - 1);
        await store.ReportDidRefreshAsync(Report());
        await store.LoadAccountCodeAsync();
        Assert.Equal(sent, _server.Requests.Count);

        _now = _now.AddSeconds(1);
        await store.ReportDidRefreshAsync(Report());
        Assert.Equal(CloudSyncStatus.Uploaded(_now), store.Status);
    }

    [Fact]
    public async Task ExpiredSignInGoesBackToWaiting()
    {
        var store = Make();
        await store.ReportDidRefreshAsync(Report());
        Assert.NotNull(store.AccountCode);

        _server.Fail = _ => new FakeCloudKit.Failure(421, "AUTHENTICATION_REQUIRED");
        _cost = 2;
        await store.ReportDidRefreshAsync(Report(2));

        Assert.Equal(CloudSyncStatus.Waiting, store.Status);
        Assert.Null(store.AccountCode);
        Assert.Null(_tokens.LoadToken());
        Assert.True(store.CanSignIn);
    }

    [Fact]
    public async Task SignOutForgetsTheTokenAndTheUploadState()
    {
        var store = Make();
        await store.ReportDidRefreshAsync(Report());

        store.SignOut();
        var sent = _server.Requests.Count;
        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncStatus.Waiting, store.Status);
        Assert.Null(store.AccountCode);
        Assert.Null(_tokens.LoadToken());
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncLastUploadHash));
        Assert.Null(Settings.GetString(SettingsKeys.CloudSyncConfirmedAccount));
        Assert.Equal(sent, _server.Requests.Count);
    }

    [Fact]
    public async Task ExportFailureIsReported()
    {
        var store = Make(export: _ => throw DataSourceError.EmptyInput("Mobile export output"));

        await store.ReportDidRefreshAsync(Report());

        Assert.Equal(CloudSyncState.Failed, store.Status.State);
        Assert.Contains("Mobile export output", store.Status.Message);
        Assert.Empty(_server.Modifies);
    }

    [Fact]
    public async Task PreviewRunsNeverSync()
    {
        var store = Make(isPreview: true);

        await store.ReportDidRefreshAsync(Report());
        await store.LoadAccountCodeAsync();
        store.CompleteSignIn("ignored");

        Assert.False(store.CanSignIn);
        Assert.Empty(_server.Requests);
        Assert.Equal(0, _exports);
        Assert.Equal(_server.Token, _tokens.LoadToken());
    }

    [Fact]
    public void ContentHashIgnoresExportTimeAndKeyOrder()
    {
        static string Hash(string json)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            return SnapshotPayload.ContentHash(SnapshotPayload.Decompress(FakeCloudKit.Gzip(json)), bytes);
        }

        var first = Hash("""{"generated_at":"2026-01-01T00:00:00Z","a":1,"b":[{"x":1,"y":"é"}]}""");
        Assert.Equal(first, Hash("""{"b":[{"y":"é","x":1}],"a":1,"generated_at":"2026-02-02T00:00:00Z"}"""));
        Assert.NotEqual(first, Hash("""{"a":2,"b":[{"x":1,"y":"é"}]}"""));
        // 只去掉顶层的。
        Assert.NotEqual(Hash("""{"b":{"generated_at":1}}"""), Hash("""{"b":{"generated_at":2}}"""));
    }
}
