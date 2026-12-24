using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Kanjo.Core.Tests;

/// <summary>
/// 假的 CloudKit Web Services：只认「当前」那个 web auth token（用过就换），记下每个请求。
/// 没有任何真实网络。
/// </summary>
internal sealed class FakeCloudKit : HttpMessageHandler
{
    public const string ApiToken = "api-token";
    public const string UploadHost = "upload.example.test";

    public sealed record Seen(HttpMethod Method, Uri Uri, byte[] Body, string? ContentType)
    {
        public string Path => Uri.AbsolutePath;

        public string? Query(string name) => Uri.Query.TrimStart('?').Split('&')
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2 && p[0] == name)
            .Select(p => Uri.UnescapeDataString(p[1]))
            .FirstOrDefault();

        public JsonObject Json => (JsonObject)JsonNode.Parse(Body)!;
    }

    public sealed record Failure(int Status, string? Code, double? RetryAfter = null);

    private readonly object _lock = new();
    private readonly List<Seen> _requests = [];
    private int _issued;
    private int _inFlight;

    public string Token { get; private set; } = "first+token/==";
    public int MaxInFlight { get; private set; }
    public TimeSpan Delay { get; init; }
    /// <summary>换发的令牌放在哪个响应头里。</summary>
    public string RotationHeader { get; set; } = CloudKitWebClient.RotatedTokenHeader;
    /// <summary>不放响应头、放进正文 —— 没有来源的猜测形状，只用来测那条防御分支。</summary>
    public bool RotateInBody { get; set; }
    /// <summary>sign-in 页地址用哪个字段名。</summary>
    public string RedirectField { get; set; } = "redirectURL";
    /// <summary>返回非 null 时这个请求按它失败（令牌照样换掉，登录类错误除外）。</summary>
    public Func<Seen, Failure?>? Fail { get; set; }
    /// <summary>records/modify 里某条记录的错误码。</summary>
    public string? RecordError { get; set; }

    public IReadOnlyList<Seen> Requests
    {
        get
        {
            lock (_lock) return [.. _requests];
        }
    }

    public IReadOnlyList<Seen> Modifies => [.. Requests.Where(r => r.Path.EndsWith("records/modify"))];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var seen = new Seen(request.Method, request.RequestUri!, body, request.Content?.Headers.ContentType?.MediaType);
        var api = seen.Uri.Host == "api.apple-cloudkit.com";
        lock (_lock)
        {
            _requests.Add(seen);
            if (api) MaxInFlight = Math.Max(MaxInFlight, ++_inFlight);
        }
        try
        {
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            lock (_lock) return Answer(seen, api);
        }
        finally
        {
            if (api)
            {
                lock (_lock) _inFlight--;
            }
        }
    }

    private HttpResponseMessage Answer(Seen seen, bool api)
    {
        var sent = seen.Query("ckWebAuthToken");
        var failure = Fail?.Invoke(seen);
        if (api && sent != Token)
        {
            failure = new Failure(421, "AUTHENTICATION_REQUIRED");
        }

        string? rotated = null;
        if (api && sent is not null && failure?.Status is not (401 or 421))
        {
            rotated = Token = $"t{++_issued}+/=";
        }

        JsonObject reply;
        if (failure is not null)
        {
            reply = [];
            if (failure.Code is not null)
            {
                reply["uuid"] = "u";
                reply["serverErrorCode"] = failure.Code;
                reply["reason"] = "because";
            }
            if (failure.RetryAfter is { } wait) reply["retryAfter"] = wait;
            if (failure.Status == 421) reply[RedirectField] = "https://idmsa.apple.example.test/sign-in?x=1";
        }
        else if (seen.Uri.Host == UploadHost)
        {
            reply = new JsonObject
            {
                ["singleFile"] = new JsonObject
                {
                    ["wrappingKey"] = "wrap",
                    ["fileChecksum"] = "sum",
                    ["receipt"] = "receipt-" + seen.Path.Split('/')[^1],
                    ["referenceChecksum"] = "ref",
                    ["size"] = seen.Body.Length,
                },
            };
        }
        else if (seen.Path.EndsWith("public/users/caller"))
        {
            reply = new JsonObject { ["users"] = new JsonArray(new JsonObject { ["userRecordName"] = "abc" }) };
        }
        else if (seen.Path.EndsWith("private/assets/upload"))
        {
            reply = new JsonObject
            {
                ["tokens"] = new JsonArray([.. seen.Json["tokens"]!.AsArray().Select(t => (JsonNode)new JsonObject
                {
                    ["recordName"] = (string)t!["recordName"]!,
                    ["fieldName"] = (string)t!["fieldName"]!,
                    ["url"] = $"https://{UploadHost}/asset/{(string)t!["recordName"]!}",
                })]),
            };
        }
        else
        {
            reply = new JsonObject
            {
                ["records"] = new JsonArray([.. seen.Json["operations"]!.AsArray().Select(o =>
                {
                    var result = new JsonObject { ["recordName"] = (string)o!["record"]!["recordName"]! };
                    if (RecordError is not null)
                    {
                        result["serverErrorCode"] = RecordError;
                        result["reason"] = "because";
                    }
                    return (JsonNode)result;
                })]),
            };
        }

        if (rotated is not null && RotateInBody) reply["ckWebAuthToken"] = rotated;
        var response = new HttpResponseMessage((HttpStatusCode)(failure?.Status ?? 200))
        {
            Content = new StringContent(reply.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (rotated is not null && !RotateInBody)
        {
            response.Headers.Add(RotationHeader, rotated);
        }
        return response;
    }

    public static byte[] Gzip(string text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }
        return output.ToArray();
    }
}
