using Microsoft.Win32;

namespace Kanjo.Core;

/// <summary>
/// Apple 登录页跳回来的那个地址。<see cref="Url"/> 要在 CloudKit Console 建 API token 时填进
/// Sign in Callback → URL Redirect。
/// Console 是否接受 <c>cloudkit-&lt;容器 id&gt;://</c> 这类自定义 scheme 只有第三方说法，Apple 现行文档没写明。
/// </summary>
public static class CloudSignInCallback
{
    public const string Scheme = "cloudkit-icloud.com.lanshuagent.kanjo";
    public const string Host = "cloudkit-sign-in";
    public const string Url = Scheme + "://" + Host;
    /// <summary>注册的命令行开关：浏览器拉起的进程靠它认出自己只是来送回调的。</summary>
    public const string Argument = "--cloudkit-callback";

    private const int MaxLength = 8192;

    /// <summary>只认本应用的回调地址：scheme、host 对得上，长度合理，没有空白和控制字符。</summary>
    public static Uri? Parse(string? url) =>
        url is { Length: > 0 and <= MaxLength } &&
        !url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Scheme && uri.Host == Host
            ? uri
            : null;

    /// <summary>
    /// 命令行里有回调开关时返回 true，<paramref name="url"/> 是紧跟着的回调地址（不像回调地址就是 null）。
    /// 带这个开关的进程除了转发什么都不做：地址是网页能控制的内容，不能让它带出别的参数。
    /// </summary>
    public static bool IsCallbackLaunch(string[] args, out string? url)
    {
        var index = Array.IndexOf(args, Argument);
        url = index >= 0 && index + 1 < args.Length && Parse(args[index + 1]) is not null ? args[index + 1] : null;
        return index >= 0;
    }
}

/// <summary>自定义 URL scheme 的按用户注册（生产写 HKCU，测试用假实现）。</summary>
public interface IUrlSchemeRegistrar
{
    /// <summary>让 <c>scheme://</c> 链接启动 <paramref name="executablePath"/>。</summary>
    bool Register(string scheme, string executablePath);

    bool Unregister(string scheme);
}

/// <summary><c>HKCU\Software\Classes\&lt;scheme&gt;</c>。只在用户点「登录」时写，卸载时删掉。</summary>
public sealed class WindowsUrlSchemeRegistrar : IUrlSchemeRegistrar
{
    private const string ClassesPath = @"Software\Classes\";

    public static string Command(string executablePath) =>
        $"\"{executablePath}\" {CloudSignInCallback.Argument} \"%1\"";

    public bool Register(string scheme, string executablePath)
    {
        if (!OperatingSystem.IsWindows() || !IsPlainName(scheme)) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(ClassesPath + scheme);
            key.SetValue(null, "URL:Kanjo iCloud sign-in");
            key.SetValue("URL Protocol", "");
            using var command = key.CreateSubKey(@"shell\open\command");
            command.SetValue(null, Command(executablePath));
            return true;
        }
        catch (Exception)
        {
            // 组策略可能禁止写：登录做不了，别的照常。
            return false;
        }
    }

    public bool Unregister(string scheme)
    {
        // 空名字会变成删整个 Classes。
        if (!OperatingSystem.IsWindows() || !IsPlainName(scheme)) return false;
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(ClassesPath + scheme, throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception)
        {
            // 删不掉也不该让卸载失败。
            return false;
        }
    }

    private static bool IsPlainName(string scheme) => !string.IsNullOrWhiteSpace(scheme) && !scheme.Contains('\\');
}

public enum CloudSignInFailure
{
    /// <summary>没拿到 Apple 的登录页（断网、token 不对……）。</summary>
    Request,
    /// <summary>回调地址没注册上（组策略，或用 <c>dotnet Kanjo.dll</c> 跑的开发版）。</summary>
    Registration,
    /// <summary>浏览器没打开。</summary>
    Browser,
    /// <summary>账户确认之前来了两个不一样的回调：已经退出登录，要重新登录。</summary>
    Conflict,
}

public sealed record CloudSignInProblem(CloudSignInFailure Failure, string? Detail = null);

/// <summary>
/// 一次「登录 iCloud」的全过程。回调地址谁都能拼，所以只认用户自己点过登录、还在有效期内的那一次，
/// 用一次就作废；否则网页或别的程序可以塞进它自己账户的令牌，让数据传到它那里。
/// 登录之后还要用户核对账户识别码（<see cref="CloudSyncStore.ConfirmAccount"/>）才会上传。
/// 「正在等回调」只记在内存里：程序重启过，之前的回调一律不认。
/// </summary>
public sealed class CloudSignIn : IDisposable
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly CloudSyncStore _store;
    private readonly IUrlSchemeRegistrar _registrar;
    private readonly Func<Uri, bool> _openUrl;
    private readonly string? _executablePath;
    private readonly Func<DateTimeOffset> _clock;
    private DateTimeOffset? _expiresAt;
    private Timer? _expiry;
    private bool _starting;
    /// <summary>开始 / 取消 / 收到回调都加一：过时的那一次不能再改状态。</summary>
    private int _attempt;
    /// <summary>串起回调的处理：判断和存令牌之间不能插进第二个回调。</summary>
    private readonly object _callbackLock = new();
    /// <summary>
    /// 这一次登录认下的回调令牌。网页可能抢在 Apple 之前塞进一个，那么账户确认之前还会来一个不一样的。
    /// </summary>
    private string? _accepted;

    /// <param name="openUrl">用系统浏览器打开网址，返回是否打开了。</param>
    public CloudSignIn(CloudSyncStore store, IUrlSchemeRegistrar registrar, Func<Uri, bool> openUrl,
        string? executablePath = null, Func<DateTimeOffset>? clock = null)
    {
        _store = store;
        _registrar = registrar;
        _openUrl = openUrl;
        _executablePath = executablePath ?? Environment.ProcessPath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>正在向 Apple 要登录页，或浏览器开着、在等回调。</summary>
    public bool IsPending
    {
        get
        {
            lock (_lock) return _starting || _expiresAt is { } at && _clock() < at;
        }
    }

    public CloudSignInProblem? Problem { get; private set; }

    /// <summary>可能在后台线程触发。</summary>
    public event Action? Changed;

    /// <summary>用户点了「登录」：要登录页、注册回调、开浏览器。</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        int attempt;
        lock (_lock)
        {
            if (_starting || !_store.CanSignIn) return;
            Reset();
            _starting = true;
            attempt = _attempt;
        }
        Changed?.Invoke();

        CloudSignInProblem? problem = null;
        try
        {
            var page = await _store.GetSignInUrlAsync(cancellationToken).ConfigureAwait(false);
            lock (_lock)
            {
                if (attempt != _attempt) return; // 期间用户取消了。
                if (_executablePath is not { Length: > 0 } executable ||
                    Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
                    !_registrar.Register(CloudSignInCallback.Scheme, executable))
                {
                    problem = new CloudSignInProblem(CloudSignInFailure.Registration);
                }
                else
                {
                    // 先记下「在等」再开浏览器：已经登录过的浏览器会立刻跳回来。
                    _expiresAt = _clock() + Lifetime;
                    _starting = false;
                    _expiry = new Timer(_ => Expire(attempt), null, Lifetime, Timeout.InfiniteTimeSpan);
                }
            }
            if (problem is null && !_openUrl(page)) problem = new CloudSignInProblem(CloudSignInFailure.Browser);
        }
        catch (CloudKitException e)
        {
            problem = new CloudSignInProblem(CloudSignInFailure.Request, e.Message);
        }
        finally
        {
            var changed = false;
            lock (_lock)
            {
                if (attempt == _attempt)
                {
                    changed = true;
                    _starting = false;
                    if (problem is not null)
                    {
                        Reset();
                        Problem = problem;
                    }
                }
            }
            if (changed) Changed?.Invoke();
        }
    }

    /// <summary>不等了（取消按钮、关掉同步、退出登录）。</summary>
    public void Cancel()
    {
        lock (_lock)
        {
            _accepted = null; // 用户自己停下或退出了。
            if (!_starting && _expiresAt is null && Problem is null) return;
            Reset();
        }
        Changed?.Invoke();
    }

    /// <summary>另一个进程转来的回调地址。返回是否接受。</summary>
    /// <param name="showUser">
    /// 要让用户看设置页时调用：认下了、令牌已经存好时立刻调用（不等识别码取回来）；
    /// 或者两次回调对不上、已经退出登录时。
    /// </param>
    public async Task<bool> HandleCallbackAsync(string url, Action? showUser = null,
        CancellationToken cancellationToken = default)
    {
        if (CloudSignInCallback.Parse(url) is not { } callback ||
            CloudKitWebClient.WebAuthTokenFromCallback(callback) is not { } token)
        {
            return false;
        }
        bool conflict;
        lock (_callbackLock)
        {
            lock (_lock)
            {
                conflict = _accepted is { } earlier && earlier != token && !_store.HasConfirmedAccount;
                // 没有用户发起、还没过期的登录：忽略。
                if (!conflict && (_expiresAt is not { } expires || _clock() >= expires || !_store.IsEnabled))
                {
                    return false;
                }
                Reset();
                if (!conflict) _accepted = token;
            }
            if (conflict)
            {
                // 分不清哪一个是用户自己的：两个都不用。
                _store.SignOut();
                lock (_lock) Problem = new CloudSignInProblem(CloudSignInFailure.Conflict);
            }
            else
            {
                _store.CompleteSignIn(token);
            }
        }
        Changed?.Invoke();
        showUser?.Invoke();
        if (conflict) return false;
        // 马上用掉一次：经过浏览器和命令行的那个令牌随即作废，识别码也能显示出来。
        await _store.LoadAccountCodeAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public void Dispose()
    {
        lock (_lock) Reset();
    }

    private void Expire(int attempt)
    {
        lock (_lock)
        {
            if (attempt != _attempt) return;
            Reset();
        }
        Changed?.Invoke();
    }

    /// <summary>调用方持有 <see cref="_lock"/>。</summary>
    private void Reset()
    {
        _attempt++;
        _expiresAt = null;
        _starting = false;
        _accepted = null;
        Problem = null;
        _expiry?.Dispose();
        _expiry = null;
    }
}
