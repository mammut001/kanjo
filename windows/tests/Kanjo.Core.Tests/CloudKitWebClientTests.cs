using System.Net;
using System.Text;
using Xunit;

namespace Kanjo.Core.Tests;

public sealed class CloudKitWebClientTests : KanjoTestCase
{
    private static readonly SnapshotRecord Snapshot = new("DEVICE-1", "test-pc",
        new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero), 1, [0x1f, 0x8b, 0x00, 0x1a, 0xff]);

    private static (CloudKitWebClient Client, FakeCloudKit Server, InMemoryCloudKitTokenStorage Tokens) Make(
        string? apiToken = FakeCloudKit.ApiToken, bool signedIn = true, FakeCloudKit? server = null)
    {
        server ??= new FakeCloudKit();
        var tokens = new InMemoryCloudKitTokenStorage(signedIn ? server.Token : null);
        return (new CloudKitWebClient(tokens, () => apiToken, server), server, tokens);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \r\n")]
    public async Task NoApiTokenMeansNoTraffic(string? apiToken)
    {
        var (client, server, tokens) = Make(apiToken);

        Assert.False(client.IsConfigured);
        Assert.False(client.IsSignedIn);
        foreach (var call in new Func<Task>[]
                 {
                     () => client.SaveSnapshotAsync(Snapshot),
                     () => client.CurrentUserRecordNameAsync(),
                     () => client.GetSignInUrlAsync(),
                 })
        {
            var e = await Assert.ThrowsAsync<CloudKitException>(call);
            Assert.Equal(CloudKitErrorKind.NotConfigured, e.Kind);
        }
        Assert.Empty(server.Requests);
        Assert.Equal(server.Token, tokens.LoadToken());
    }

    [Fact]
    public async Task SaveSnapshotRequestShapes()
    {
        var (client, server, _) = Make();

        await client.SaveSnapshotAsync(Snapshot);

        var requests = server.Requests;
        Assert.Equal(4, requests.Count);
        const string root = "/database/1/iCloud.com.lanshuagent.kanjo/production/private/";

        var issue = requests[0];
        Assert.Equal(HttpMethod.Post, issue.Method);
        Assert.Equal("https", issue.Uri.Scheme);
        Assert.Equal(root + "assets/upload", issue.Path);
        Assert.Equal(FakeCloudKit.ApiToken, issue.Query("ckAPIToken"));
        Assert.Equal("application/json", issue.ContentType);
        var wanted = issue.Json["tokens"]!.AsArray();
        Assert.Equal(["DEVICE-1", "latest"], wanted.Select(t => (string)t!["recordName"]!));
        Assert.All(wanted, t =>
        {
            Assert.Equal("Snapshot", (string)t!["recordType"]!);
            Assert.Equal("payload", (string)t!["fieldName"]!);
        });

        // 上传地址是预签名的：原样发字节，不带任何令牌。
        Assert.All(requests.Skip(1).Take(2), upload =>
        {
            Assert.Equal(HttpMethod.Post, upload.Method);
            Assert.Equal(FakeCloudKit.UploadHost, upload.Uri.Host);
            Assert.Equal(string.Empty, upload.Uri.Query);
            Assert.Equal("application/octet-stream", upload.ContentType);
            Assert.Equal(Snapshot.Payload, upload.Body);
        });

        var modify = requests[3];
        Assert.Equal(root + "records/modify", modify.Path);
        var operations = modify.Json["operations"]!.AsArray();
        Assert.Equal(2, operations.Count);
        foreach (var (operation, name) in operations.Zip(["DEVICE-1", "latest"]))
        {
            Assert.Equal("forceUpdate", (string)operation!["operationType"]!);
            var record = operation["record"]!;
            Assert.Equal("Snapshot", (string)record["recordType"]!);
            Assert.Equal(name, (string)record["recordName"]!);
            var fields = record["fields"]!.AsObject();
            Assert.Equal(["deviceName", "generatedAt", "schemaVersion", "payload"], fields.Select(f => f.Key));
            Assert.Equal("test-pc", (string)fields["deviceName"]!["value"]!);
            Assert.Equal(Snapshot.GeneratedAt.ToUnixTimeMilliseconds(), (long)fields["generatedAt"]!["value"]!);
            Assert.Equal("TIMESTAMP", (string)fields["generatedAt"]!["type"]!);
            Assert.Equal(1, (int)fields["schemaVersion"]!["value"]!);
            var asset = fields["payload"]!["value"]!;
            Assert.Equal("receipt-" + name, (string)asset["receipt"]!);
            Assert.Equal("wrap", (string)asset["wrappingKey"]!);
            Assert.Equal("sum", (string)asset["fileChecksum"]!);
            Assert.Equal("ref", (string)asset["referenceChecksum"]!);
            Assert.Equal(Snapshot.Payload.Length, (int)asset["size"]!);
        }
    }

    [Theory]
    [InlineData("X-Apple-CloudKit-Web-Auth-Token")]
    [InlineData("X-Apple-CloudKit-Session")]
    [InlineData(null)] // 正文：没有来源的防御分支。
    public async Task EveryReplyRotatesTheStoredToken(string? header)
    {
        var (client, server, tokens) = Make();
        if (header is null) server.RotateInBody = true;
        else server.RotationHeader = header;

        Assert.Equal("abc", await client.CurrentUserRecordNameAsync());
        // '+'、'/'、'=' 按 Apple 文档编码。
        Assert.Contains("ckWebAuthToken=first%2Btoken%2F%3D%3D", server.Requests[0].Uri.AbsoluteUri);
        Assert.Equal("t1+/=", tokens.LoadToken());

        await client.SaveSnapshotAsync(Snapshot);
        Assert.Equal("t3+/=", tokens.LoadToken());
        Assert.Equal(["first+token/==", "t1+/=", "t2+/="],
            server.Requests.Select(r => r.Query("ckWebAuthToken")).OfType<string>());
    }

    [Fact]
    public async Task UsersCallerIsAPublicDatabaseGet()
    {
        var (client, server, _) = Make();

        await client.CurrentUserRecordNameAsync();

        var request = Assert.Single(server.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/database/1/iCloud.com.lanshuagent.kanjo/production/public/users/caller", request.Path);
    }

    [Theory]
    [InlineData(421, "AUTHENTICATION_REQUIRED", CloudKitErrorKind.SignedOut)]
    [InlineData(401, "AUTHENTICATION_FAILED", CloudKitErrorKind.SignedOut)]
    [InlineData(421, null, CloudKitErrorKind.SignedOut)]
    [InlineData(413, "QUOTA_EXCEEDED", CloudKitErrorKind.QuotaExceeded)]
    [InlineData(429, "THROTTLED", CloudKitErrorKind.Throttled)]
    [InlineData(429, null, CloudKitErrorKind.Throttled)]
    [InlineData(503, "TRY_AGAIN_LATER", CloudKitErrorKind.Throttled)]
    [InlineData(409, "ZONE_BUSY", CloudKitErrorKind.Throttled)]
    [InlineData(500, "INTERNAL_ERROR", CloudKitErrorKind.Server)]
    [InlineData(400, "BAD_REQUEST", CloudKitErrorKind.Server)]
    public async Task ServerErrorsAreMapped(int status, string? code, CloudKitErrorKind kind)
    {
        var (client, server, tokens) = Make();
        server.Fail = _ => new FakeCloudKit.Failure(status, code, RetryAfter: 30);

        var e = await Assert.ThrowsAsync<CloudKitException>(() => client.CurrentUserRecordNameAsync());

        Assert.Equal(kind, e.Kind);
        Assert.Equal(TimeSpan.FromSeconds(30), e.RetryAfter);
        Assert.DoesNotContain("token", e.Message, StringComparison.OrdinalIgnoreCase);
        // 掉登录就丢掉令牌；别的错误里服务器照样换了令牌，要存下来。
        Assert.Equal(kind == CloudKitErrorKind.SignedOut ? null : "t1+/=", tokens.LoadToken());
        Assert.Equal(kind != CloudKitErrorKind.SignedOut, client.IsSignedIn);
    }

    [Fact]
    public async Task TheWebAuthTokenHeaderWinsOverTheSessionHeader()
    {
        var both = new HeaderHandler(("X-Apple-CloudKit-Session", "second"),
            ("X-Apple-CloudKit-Web-Auth-Token", "first"));
        var tokens = new InMemoryCloudKitTokenStorage("old");
        var client = new CloudKitWebClient(tokens, () => FakeCloudKit.ApiToken, both);

        await client.CurrentUserRecordNameAsync();

        Assert.Equal("first", tokens.LoadToken());
    }

    private sealed class HeaderHandler(params (string Name, string Value)[] headers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"userRecordName":"abc"}""", Encoding.UTF8, "application/json"),
            };
            foreach (var (name, value) in headers) response.Headers.Add(name, value);
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData(30000.0, 3600)] // 万一单位是毫秒：最多等一小时。
    [InlineData(3600.0, 3600)]
    [InlineData(30.0, 30)]
    public async Task RetryAfterIsCappedAtAnHour(double sent, int seconds)
    {
        var (client, server, _) = Make();
        server.Fail = _ => new FakeCloudKit.Failure(429, "THROTTLED", sent);

        var e = await Assert.ThrowsAsync<CloudKitException>(() => client.CurrentUserRecordNameAsync());

        Assert.Equal(TimeSpan.FromSeconds(seconds), e.RetryAfter);
    }

    [Theory]
    [InlineData("QUOTA_EXCEEDED", CloudKitErrorKind.QuotaExceeded)]
    [InlineData("ACCESS_DENIED", CloudKitErrorKind.Server)]
    public async Task PerRecordErrorsFailTheSave(string code, CloudKitErrorKind kind)
    {
        var (client, server, _) = Make();
        server.RecordError = code;

        var e = await Assert.ThrowsAsync<CloudKitException>(() => client.SaveSnapshotAsync(Snapshot));

        Assert.Equal(kind, e.Kind);
    }

    [Fact]
    public async Task FailedAssetUploadIsNotASignOut()
    {
        var (client, server, tokens) = Make();
        server.Fail = r => r.Uri.Host == FakeCloudKit.UploadHost ? new FakeCloudKit.Failure(401, null) : null;

        var e = await Assert.ThrowsAsync<CloudKitException>(() => client.SaveSnapshotAsync(Snapshot));

        Assert.Equal(CloudKitErrorKind.Server, e.Kind);
        Assert.Equal("t1+/=", tokens.LoadToken());
        Assert.Empty(server.Modifies);
    }

    [Fact]
    public async Task RequestsAreSerialized()
    {
        var (client, server, tokens) = Make(server: new FakeCloudKit { Delay = TimeSpan.FromMilliseconds(20) });

        // 并发发起也得一个一个来：假服务器对重复用过的令牌回 421。
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => client.CurrentUserRecordNameAsync())));

        Assert.Equal(1, server.MaxInFlight);
        Assert.Equal(6, server.Requests.Count);
        Assert.Equal(server.Token, tokens.LoadToken());
    }

    [Fact]
    public async Task ReplyArrivingAfterSignOutDoesNotBringTheTokenBack()
    {
        var (client, server, tokens) = Make(server: new FakeCloudKit { Delay = TimeSpan.FromMilliseconds(200) });

        var pending = client.CurrentUserRecordNameAsync();
        client.SignOut();
        await pending;

        Assert.Null(tokens.LoadToken());
        Assert.False(client.IsSignedIn);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task TokenThatCannotBeStoredIsStillUsedThisRun()
    {
        var server = new FakeCloudKit();
        var client = new CloudKitWebClient(new ReadOnlyStorage(server.Token), () => FakeCloudKit.ApiToken, server);

        await client.CurrentUserRecordNameAsync();
        await client.CurrentUserRecordNameAsync();

        Assert.Equal("t1+/=", server.Requests[1].Query("ckWebAuthToken"));
    }

    private sealed class ReadOnlyStorage(string token) : ICloudKitTokenStorage
    {
        public string? LoadToken() => token;

        public bool SaveToken(string value) => false;

        public bool DeleteToken() => false;
    }

    [Fact]
    public async Task NetworkFailureNeverShowsTheUrl()
    {
        var tokens = new InMemoryCloudKitTokenStorage("secret-web");
        var client = new CloudKitWebClient(tokens, () => "secret-api", new ThrowingHandler());

        var e = await Assert.ThrowsAsync<CloudKitException>(() => client.CurrentUserRecordNameAsync());

        Assert.Equal(CloudKitErrorKind.Network, e.Kind);
        Assert.DoesNotContain("secret", e.ToString());
        Assert.Equal("secret-web", tokens.LoadToken());
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new HttpRequestException($"failed: {request.RequestUri}");
    }

    [Theory]
    [InlineData("redirectURL")]
    [InlineData("redirectUrl")]
    public async Task SignInPageComesFromAnUnauthenticatedRequest(string field)
    {
        var (client, server, tokens) = Make(signedIn: false);
        server.RedirectField = field;
        server.Fail = _ => new FakeCloudKit.Failure(421, "AUTHENTICATION_REQUIRED");

        var url = await client.GetSignInUrlAsync();

        Assert.Equal("https://idmsa.apple.example.test/sign-in?x=1", url.AbsoluteUri);
        var request = Assert.Single(server.Requests);
        Assert.Equal(FakeCloudKit.ApiToken, request.Query("ckAPIToken"));
        Assert.Null(request.Query("ckWebAuthToken"));
        Assert.Null(tokens.LoadToken());

        client.SignIn("from-callback");
        Assert.True(client.IsSignedIn);
        Assert.Equal("from-callback", tokens.LoadToken());
    }

    [Theory]
    [InlineData("http://localhost:5000/cb?ckWebAuthToken=a%2Bb%2Fc%3D", "a+b/c=")]
    [InlineData("http://localhost:5000/cb?ckSession=a+b/c==", "a+b/c==")]
    [InlineData("http://localhost:5000/cb?ckSession=old&ckWebAuthToken=new", "new")]
    [InlineData("http://localhost:5000/cb?ckWebAuthToken=", null)]
    [InlineData("http://localhost:5000/cb", null)]
    public void TokenIsReadFromTheSignInCallback(string callback, string? expected) =>
        Assert.Equal(expected, CloudKitWebClient.WebAuthTokenFromCallback(new Uri(callback)));

    [Fact]
    public void ApiTokenComesFromEnvironmentThenFile()
    {
        var directory = TempDir();
        string? Env(string name) => null;
        Assert.Null(CloudKitApiToken.Load(Env, directory));

        File.WriteAllText(Path.Combine(directory, "cloudkit-api-token"), "  from-file\r\n", new UTF8Encoding(true));
        Assert.Equal("from-file", CloudKitApiToken.Load(Env, directory));
        Assert.Equal("from-env",
            CloudKitApiToken.Load(name => name == "KANJO_CLOUDKIT_API_TOKEN" ? " from-env " : null, directory));
        Assert.Equal("from-file", CloudKitApiToken.Load(_ => " ", directory));
    }

    [Fact]
    public void TokenFileIsEncryptedForThisUser()
    {
        var directory = Path.Combine(TempDir(), "not-created-yet");
        var storage = new DpapiCloudKitTokenStorage(directory);
        Assert.Null(storage.LoadToken());
        Assert.True(storage.DeleteToken());

        // 比凭据管理器的 2560 字节上限长。
        var token = "plain-marker-" + new string('x', 6000);
        Assert.True(storage.SaveToken(token));
        Assert.Equal(token, new DpapiCloudKitTokenStorage(directory).LoadToken());
        if (OperatingSystem.IsWindows())
        {
            var onDisk = Convert.FromBase64String(File.ReadAllText(storage.FilePath));
            Assert.DoesNotContain("plain-marker", Encoding.UTF8.GetString(onDisk));
            File.WriteAllText(storage.FilePath, "not base64 !!");
            Assert.Null(storage.LoadToken());
        }
        Assert.True(storage.DeleteToken());
        Assert.Null(new DpapiCloudKitTokenStorage(directory).LoadToken());
    }
}
