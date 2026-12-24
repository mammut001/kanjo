using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kanjo.Core;

public enum CloudKitErrorKind
{
    /// <summary>没有 API token：什么都不发。</summary>
    NotConfigured,
    /// <summary>没登录，或登录已失效。</summary>
    SignedOut,
    QuotaExceeded,
    Throttled,
    Server,
    Network,
    /// <summary>上传途中重新登录或退出了：剩下的请求不发，免得写进没确认过的账户。</summary>
    SessionChanged,
}

public sealed class CloudKitException(CloudKitErrorKind kind, string message, TimeSpan? retryAfter = null)
    : Exception(message)
{
    public CloudKitErrorKind Kind { get; } = kind;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// CloudKit Web Services 客户端：Windows 版上传手机快照用（Mac 走原生 CloudKit）。
/// 两个令牌都在 URL 查询串里，所以任何错误文案都不能带 URL。
/// web auth token 一次一换：带令牌的请求逐个排队，响应一到就先把新令牌存下来。
/// </summary>
public sealed class CloudKitWebClient : IDisposable
{
    public const string BaseUrl =
        "https://api.apple-cloudkit.com/database/1/" + SnapshotRecord.ContainerIdentifier + "/production/";

    /// <summary>
    /// 换发的令牌在响应头里。Apple 的文档只说「响应里给新令牌」、没写位置；名字和读取顺序照 Apple 自己的
    /// CloudKit JS（cdn.apple-cloudkit.com/ck/2/cloudkit.js）：先读这一个，没有再读 <see cref="SessionTokenHeader"/>。
    /// 还没有用真账号验证过。
    /// </summary>
    public const string RotatedTokenHeader = "X-Apple-CloudKit-Web-Auth-Token";

    /// <summary>CloudKit JS 读换发令牌时的第二个响应头。</summary>
    public const string SessionTokenHeader = "X-Apple-CloudKit-Session";

    /// <summary>正文里的 retryAfter 没有任何来源写明单位（这里当秒）；万一是毫秒，最多也只等这么久。</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private readonly HttpClient _http;
    private readonly ICloudKitTokenStorage _tokens;
    private readonly Func<string?> _apiToken;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _tokenLock = new();
    /// <summary>没能写进存储的新令牌：本次运行里继续用它，存储里那个已经作废。</summary>
    private string? _unsavedToken;
    /// <summary>登录 / 退出一次加一：之前那次登录的迟到响应不能把令牌写回去。</summary>
    private int _session;

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(120);

    public CloudKitWebClient(ICloudKitTokenStorage tokens, Func<string?>? apiToken = null,
        HttpMessageHandler? handler = null)
    {
        _tokens = tokens;
        _apiToken = apiToken ?? (() => CloudKitApiToken.Load());
        _http = handler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            : new HttpClient(handler, disposeHandler: false);
        // 超时按请求自己算（连正文一起）。
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public bool IsConfigured => ApiToken() is not null;

    /// <summary>当前这次登录的编号（登录 / 退出一次加一）。上传和取识别码按它绑定。</summary>
    public int Session
    {
        get
        {
            lock (_tokenLock) return _session;
        }
    }

    public bool IsSignedIn
    {
        get
        {
            if (!IsConfigured) return false;
            lock (_tokenLock) return WebToken() is not null;
        }
    }

    public void SignIn(string webAuthToken)
    {
        lock (_tokenLock)
        {
            _session++;
            _unsavedToken = _tokens.SaveToken(webAuthToken) ? null : webAuthToken;
        }
    }

    public void SignOut()
    {
        lock (_tokenLock)
        {
            _session++;
            _unsavedToken = null;
            _tokens.DeleteToken();
        }
    }

    /// <summary>Apple 的登录页地址：只带 API token 问一次，服务器回 AUTHENTICATION_REQUIRED 和 redirectURL。</summary>
    public async Task<Uri> GetSignInUrlAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var apiToken = ApiToken() ?? throw NotConfigured();
            using var request = new HttpRequestMessage(HttpMethod.Get,
                BaseUrl + "public/users/caller?ckAPIToken=" + Uri.EscapeDataString(apiToken));
            var reply = await SendAsync(request).ConfigureAwait(false);
            // 参考文档写 redirectURL；CloudKit JS 也认 redirectUrl。
            var page = Text(reply.Body, "redirectURL") ?? Text(reply.Body, "redirectUrl");
            if (page is not null && Uri.TryCreate(page, UriKind.Absolute, out var url) &&
                url.Scheme == Uri.UriSchemeHttps)
            {
                return url;
            }
            throw reply.IsSuccess
                ? Unexpected("no sign-in page")
                : Failure(Text(reply.Body, "serverErrorCode"), reply.Status, Text(reply.Body, "reason"),
                    reply.RetryAfter);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 从登录回调地址里取 web auth token。Apple 文档写的参数名是 ckWebAuthToken，也有人实测到 ckSession。
    /// </summary>
    public static string? WebAuthTokenFromCallback(Uri callback)
    {
        var pairs = callback.Query.TrimStart('?').Split('&')
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[1].Length > 0)
            .ToList();
        var found = pairs.FirstOrDefault(p => p[0] == "ckWebAuthToken") ?? pairs.FirstOrDefault(p => p[0] == "ckSession");
        return found is null ? null : Uri.UnescapeDataString(found[1]);
    }

    /// <summary>当前账户在这个容器里的用户记录名（只用来算识别码）。</summary>
    public async Task<string> CurrentUserRecordNameAsync(CancellationToken cancellationToken = default)
    {
        var reply = await CallAsync(HttpMethod.Get, "public/users/caller", null, cancellationToken)
            .ConfigureAwait(false);
        var user = reply["users"] is JsonArray { Count: > 0 } users ? users[0] as JsonObject : reply;
        return Text(user, "userRecordName") ?? throw Unexpected("no user record name");
    }

    /// <summary>
    /// 和 Mac 一样写两条记录：<c>&lt;deviceID&gt;</c> 和 <c>latest</c>，forceUpdate（有就覆盖，没有就建）。
    /// 顺序：assets/upload 要上传地址 → 把快照字节 POST 过去 → records/modify 引用拿到的回执。
    /// </summary>
    /// <param name="session">调用方核对账户时的 <see cref="Session"/>；之后换过登录就抛 SessionChanged。</param>
    public async Task SaveSnapshotAsync(SnapshotRecord snapshot, CancellationToken cancellationToken = default,
        int? session = null)
    {
        var bound = session ?? Session;
        string[] names = [snapshot.DeviceID, SnapshotRecord.LatestRecordName];
        var wanted = new JsonArray([.. names.Select(name => (JsonNode)new JsonObject
        {
            ["recordName"] = name,
            ["recordType"] = SnapshotRecord.RecordType,
            ["fieldName"] = SnapshotRecord.FieldPayload,
        })]);
        var issued = await CallAsync(HttpMethod.Post, "private/assets/upload",
            new JsonObject { ["tokens"] = wanted }, cancellationToken, bound).ConfigureAwait(false);
        var targets = Objects(issued["tokens"]);

        var operations = new JsonArray();
        foreach (var name in names)
        {
            if (Session != bound) throw SessionChanged();
            var url = Text(targets.FirstOrDefault(t => Text(t, "recordName") == name), "url");
            var asset = await UploadAssetAsync(url, snapshot.Payload, cancellationToken).ConfigureAwait(false);
            operations.Add((JsonNode)Operation(snapshot, name, asset));
        }

        var saved = await CallAsync(HttpMethod.Post, "private/records/modify",
            new JsonObject { ["operations"] = operations }, cancellationToken, bound).ConfigureAwait(false);
        var results = Objects(saved["records"]);
        // 默认 zone 没有原子性：HTTP 成功也要逐条看。
        if (results.FirstOrDefault(r => Text(r, "serverErrorCode") is not null) is { } failed)
        {
            throw Failure(Text(failed, "serverErrorCode"), 200, Text(failed, "reason"), Seconds(failed));
        }
        if (results.Count < names.Length) throw Unexpected("records missing from the reply");
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }

    private static JsonObject Operation(SnapshotRecord snapshot, string recordName, JsonObject asset) => new()
    {
        ["operationType"] = "forceUpdate",
        ["record"] = new JsonObject
        {
            ["recordType"] = SnapshotRecord.RecordType,
            ["recordName"] = recordName,
            ["fields"] = new JsonObject
            {
                [SnapshotRecord.FieldDeviceName] = new JsonObject { ["value"] = snapshot.DeviceName },
                // 不写类型的话数字会被当成整数，而这一列是日期。
                [SnapshotRecord.FieldGeneratedAt] = new JsonObject
                {
                    ["value"] = snapshot.GeneratedAt.ToUnixTimeMilliseconds(),
                    ["type"] = "TIMESTAMP",
                },
                [SnapshotRecord.FieldSchemaVersion] = new JsonObject { ["value"] = snapshot.SchemaVersion },
                [SnapshotRecord.FieldPayload] = new JsonObject { ["value"] = asset },
            },
        },
    };

    private async Task<JsonObject> UploadAssetAsync(string? url, byte[] data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps)
        {
            throw Unexpected("no upload URL");
        }
        // 上传地址是预签名的：只发快照字节，不带任何令牌。
        using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new ByteArrayContent(data) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var reply = await SendAsync(request).ConfigureAwait(false);
        if (!reply.IsSuccess)
        {
            throw new CloudKitException(
                reply.Status is 429 or 503 ? CloudKitErrorKind.Throttled : CloudKitErrorKind.Server,
                $"CloudKit: asset upload failed (HTTP {reply.Status})", reply.RetryAfter);
        }
        return reply.Body?["singleFile"] is JsonObject asset
            ? (JsonObject)asset.DeepClone()
            : throw Unexpected("no upload receipt");
    }

    /// <summary>带登录令牌的一次请求。排队、换令牌、错误归类都在这里。</summary>
    private async Task<JsonObject> CallAsync(HttpMethod method, string operation, JsonObject? body,
        CancellationToken cancellationToken, int? boundSession = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var apiToken = ApiToken() ?? throw NotConfigured();
            string webToken;
            int session;
            lock (_tokenLock)
            {
                if (boundSession is { } expected && expected != _session) throw SessionChanged();
                webToken = WebToken() ?? throw new CloudKitException(CloudKitErrorKind.SignedOut, "Not signed in to iCloud.");
                session = _session;
            }
            // 发出去以后就不再响应取消：令牌已经花掉，新的那个必须收回来。
            cancellationToken.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(method,
                BaseUrl + operation + "?ckAPIToken=" + Uri.EscapeDataString(apiToken) +
                "&ckWebAuthToken=" + Uri.EscapeDataString(webToken));
            if (body is not null)
            {
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            }
            var reply = await SendAsync(request, rotated => Keep(session, rotated)).ConfigureAwait(false);

            var code = Text(reply.Body, "serverErrorCode");
            var failure = reply.IsSuccess && code is null
                ? null
                : Failure(code, reply.Status, Text(reply.Body, "reason"), reply.RetryAfter);
            if (failure?.Kind == CloudKitErrorKind.SignedOut)
            {
                Forget(session);
                throw failure;
            }
            // 从正文取令牌纯属防御，没有任何来源说它会放在这里（CloudKit JS 只读响应头）；只在两个响应头都没有时用。
            if (reply.HeaderToken is null &&
                (Text(reply.Body, "ckWebAuthToken") ?? Text(reply.Body, "webAuthToken")) is { } fromBody)
            {
                Keep(session, fromBody);
            }
            if (failure is not null) throw failure;
            return reply.Body ?? throw Unexpected($"HTTP {reply.Status} without JSON");
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record Reply(int Status, bool IsSuccess, JsonObject? Body, string? HeaderToken, TimeSpan? RetryAfter);

    private async Task<Reply> SendAsync(HttpRequestMessage request, Action<string>? rotated = null)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout);
        try
        {
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var header = Header(response, RotatedTokenHeader) ?? Header(response, SessionTokenHeader);
            // 正文读不读得到都先把新令牌存下来。
            if (header is not null && status is not (401 or 421)) rotated?.Invoke(header);
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            var body = Parse(bytes);
            return new Reply(status, response.IsSuccessStatusCode, body, header,
                Seconds(body) ?? response.Headers.RetryAfter?.Delta);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            var why = e.Message.Contains("Token=", StringComparison.OrdinalIgnoreCase) ? "request failed" : e.Message;
            throw new CloudKitException(CloudKitErrorKind.Network, "Could not reach iCloud: " + why);
        }
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault(v => v.Length > 0) : null;

    private string? ApiToken() => _apiToken()?.Trim() is { Length: > 0 } token ? token : null;

    private string? WebToken() => _unsavedToken ?? (_tokens.LoadToken() is { Length: > 0 } token ? token : null);

    private void Keep(int session, string token)
    {
        lock (_tokenLock)
        {
            if (session != _session) return;
            _unsavedToken = _tokens.SaveToken(token) ? null : token;
        }
    }

    private void Forget(int session)
    {
        lock (_tokenLock)
        {
            if (session != _session) return;
            _unsavedToken = null;
            _tokens.DeleteToken();
        }
    }

    private static CloudKitException Failure(string? code, int status, string? reason, TimeSpan? retryAfter)
    {
        var kind = code switch
        {
            "AUTHENTICATION_REQUIRED" or "AUTHENTICATION_FAILED" => CloudKitErrorKind.SignedOut,
            "QUOTA_EXCEEDED" => CloudKitErrorKind.QuotaExceeded,
            // ZONE_BUSY 只在 CloudKit JS 的错误码表里有，参考文档没列。
            "THROTTLED" or "TRY_AGAIN_LATER" or "ZONE_BUSY" => CloudKitErrorKind.Throttled,
            null => status switch
            {
                401 or 421 => CloudKitErrorKind.SignedOut,
                413 => CloudKitErrorKind.QuotaExceeded,
                429 or 503 => CloudKitErrorKind.Throttled,
                _ => CloudKitErrorKind.Server,
            },
            _ => CloudKitErrorKind.Server,
        };
        var what = code ?? $"HTTP {status}";
        return new CloudKitException(kind,
            string.IsNullOrEmpty(reason) ? $"CloudKit: {what}" : $"CloudKit: {what} ({reason})", retryAfter);
    }

    private static CloudKitException NotConfigured() =>
        new(CloudKitErrorKind.NotConfigured, "No CloudKit API token is configured.");

    private static CloudKitException SessionChanged() =>
        new(CloudKitErrorKind.SessionChanged, "The iCloud sign-in changed during the upload.");

    private static CloudKitException Unexpected(string why) =>
        new(CloudKitErrorKind.Server, $"CloudKit returned an unexpected response: {why}.");

    private static JsonObject? Parse(byte[] bytes)
    {
        try
        {
            return JsonNode.Parse(bytes) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<JsonObject> Objects(JsonNode? node) => (node as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private static string? Text(JsonObject? node, string key) =>
        node?[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static TimeSpan? Seconds(JsonObject? node) =>
        node?["retryAfter"] is JsonValue value && value.TryGetValue<double>(out var seconds) && seconds is > 0 and < 86400
            ? TimeSpan.FromSeconds(Math.Min(seconds, MaxRetryAfter.TotalSeconds))
            : null;
}
