using System.IO.Pipes;
using System.Text;

namespace Kanjo.Core;

/// <summary>
/// 第二个进程要告诉正在运行的实例做什么：把面板弹出来，或者交给它一个 iCloud 登录回调地址。
/// 管道里是一行文本：动词，带参数时后面跟一个空格和参数。
/// </summary>
public readonly record struct SingleInstanceMessage
{
    private const string ActivateVerb = "Activate";
    private const string SignInVerb = "SignInCallback";

    /// <summary>超过这个长度的行不认。</summary>
    public const int MaxLineLength = 8300;

    private readonly string? _verb;

    private SingleInstanceMessage(string verb, string? argument)
    {
        _verb = verb;
        Argument = argument;
    }

    /// <summary>激活已运行实例的面板（第二次启动时托盘图标已经在了）。</summary>
    public static SingleInstanceMessage Activate { get; } = new(ActivateVerb, null);

    public static SingleInstanceMessage SignInCallback(string url) => new(SignInVerb, url);

    /// <summary>登录回调地址（里面带令牌）。</summary>
    public string? Argument { get; }

    public bool IsActivate => _verb == ActivateVerb;

    public bool IsSignInCallback => _verb == SignInVerb && Argument is not null;

    public string ToLine() => Argument is null ? _verb ?? "" : $"{_verb} {Argument}";

    public static SingleInstanceMessage? Parse(string line)
    {
        if (line.Length > MaxLineLength) return null;
        var parts = line.Trim().Split(' ');
        return parts switch
        {
            [ActivateVerb] => Activate,
            [SignInVerb, { Length: > 0 } url] => SignInCallback(url),
            _ => null,
        };
    }

    /// <summary>只给动词：参数里有令牌，不能跟着进日志或测试输出。</summary>
    public override string ToString() => _verb ?? "";
}

/// <summary>
/// 单实例的传输层：一个名字 → 一个「主实例」+ 一条能把消息送过去的通道。
/// 生产用 <see cref="NamedPipeSingleInstanceTransport"/>（命名 Mutex + 命名管道），测试用假实现。
/// </summary>
public interface ISingleInstanceTransport : IDisposable
{
    /// <summary>尝试成为主实例。已经有一个主实例时返回 false。</summary>
    bool TryRegister(string name);

    /// <summary>主实例开始接收消息（后台线程）。</summary>
    void StartListening(string name, Action<SingleInstanceMessage> onMessage);

    /// <summary>把消息发给主实例。没有主实例 / 发送失败时返回 false。</summary>
    bool Send(string name, SingleInstanceMessage message);
}

/// <summary>
/// 单实例：第一个进程成为主实例并等待消息，之后的进程把「激活面板」发给它然后退出
/// （Mac 上第二次打开 App 由系统激活已有实例，Windows 没有这个机制）。
/// </summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    public const string DefaultName = "Kanjo";

    private readonly object _lock = new();
    private readonly ISingleInstanceTransport _transport;
    private readonly string _name;
    private bool _pendingActivation;
    private bool _disposed;

    public SingleInstanceCoordinator(ISingleInstanceTransport? transport = null, string name = DefaultName)
    {
        _transport = transport ?? new NamedPipeSingleInstanceTransport();
        _name = name;
        IsPrimary = _transport.TryRegister(name);
        if (IsPrimary) _transport.StartListening(name, Handle);
    }

    /// <summary>本进程是否是要留在托盘里的那一个。</summary>
    public bool IsPrimary { get; }

    /// <summary>主实例收到「激活」请求（托盘要把面板弹出来）。可能在后台线程触发。</summary>
    public event Action? ActivateRequested;

    /// <summary>
    /// 主实例收到 iCloud 登录回调地址。可能在后台线程触发。没有订阅者时直接丢掉：
    /// 那时还没人能发起过登录。
    /// </summary>
    public event Action<string>? SignInCallbackReceived;

    /// <summary>
    /// 启动瞬间就收到「激活」（托盘还没建好）时先记下；订阅 <see cref="ActivateRequested"/> 之后
    /// 调用一次，把积压的请求补发出去。
    /// </summary>
    public bool FlushPending()
    {
        bool fire;
        lock (_lock)
        {
            if (_disposed || !_pendingActivation) return false;
            _pendingActivation = false;
            fire = ActivateRequested is not null;
        }
        if (fire) ActivateRequested?.Invoke();
        return fire;
    }

    /// <summary>非主实例：让主实例把面板弹出来。返回是否送达。</summary>
    public bool RequestActivation() => _transport.Send(_name, SingleInstanceMessage.Activate);

    private void Handle(SingleInstanceMessage message)
    {
        if (message.IsSignInCallback)
        {
            Action<string>? callback;
            lock (_lock) callback = _disposed ? null : SignInCallbackReceived;
            callback?.Invoke(message.Argument!);
            return;
        }
        if (!message.IsActivate) return;
        Action? handler;
        lock (_lock)
        {
            if (_disposed) return;
            handler = ActivateRequested;
            if (handler is null)
            {
                // 托盘还没接上（启动瞬间的第二份实例）：等订阅者来了再弹。
                _pendingActivation = true;
                return;
            }
        }
        handler();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            ActivateRequested = null;
            SignInCallbackReceived = null;
        }
        _transport.Dispose();
    }
}

/// <summary>
/// 命名 Mutex（判断谁是主实例）+ 命名管道（传消息）。名字带当前用户名，
/// 同一台机器上的多个用户各有一个实例；管道名加随机后缀避免和别的程序撞。
/// </summary>
public sealed class NamedPipeSingleInstanceTransport : ISingleInstanceTransport
{
    /// <summary>一个连接从连上到收完一行的最长时间。超过就断开，继续等下一个连接。</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);

    private Mutex? _mutex;
    private bool _ownsMutex;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public string PipeNameFor(string name)
    {
        var user = Environment.UserName.ToLowerInvariant();
        var safeName = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var safeUser = new string(user.Where(char.IsLetterOrDigit).ToArray());
        return $"kanjo-{safeName}-{safeUser}-activate";
    }

    public bool TryRegister(string name)
    {
        var mutexName = OperatingSystem.IsWindows() ? $"Local\\{PipeNameFor(name)}" : PipeNameFor(name);
        try
        {
            _mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
            _ownsMutex = createdNew;
            return createdNew;
        }
        catch (Exception)
        {
            // 名字冲突 / 没有权限：当作主实例（宁可多开也不要开不起来）。
            _mutex?.Dispose();
            _mutex = null;
            _ownsMutex = false;
            return true;
        }
    }

    public void StartListening(string name, Action<SingleInstanceMessage> onMessage)
    {
        var pipeName = PipeNameFor(name);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _listenTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8, false, 256, leaveOpen: true);
                    // 对端连上了却不把这一行发完：超时就丢掉这个连接，别让它一直占着唯一的管道实例。
                    string? line;
                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        readCts.CancelAfter(ReadTimeout);
                        try
                        {
                            line = await ReadLineAsync(reader, readCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            line = null;
                        }
                    }
                    if (line is not null && SingleInstanceMessage.Parse(line) is { } message)
                    {
                        onMessage(message);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    // 管道被别人占用 / 关闭：稍等一下再等一下一个连接。
                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(100), token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }, token);
    }

    public bool Send(string name, SingleInstanceMessage message)
    {
        var pipeName = PipeNameFor(name);
        try
        {
            // 带令牌的消息只交给本用户建的管道（管道名能被别的用户抢先占用）。
            var options = message.Argument is null ? PipeOptions.None : PipeOptions.CurrentUserOnly;
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, options);
            client.Connect(2000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 256, leaveOpen: true)
            {
                AutoFlush = true,
            };
            writer.WriteLine(message.ToLine());
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>读一行，超过长度上限就放弃（不能让对端把内存撑满）。</summary>
    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken token)
    {
        var line = new StringBuilder();
        var buffer = new char[256];
        while (line.Length <= SingleInstanceMessage.MaxLineLength)
        {
            var read = await reader.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) return line.Length == 0 ? null : line.ToString().TrimEnd('\r');
            var end = Array.IndexOf(buffer, '\n', 0, read);
            line.Append(buffer, 0, end < 0 ? read : end);
            if (end >= 0) return line.ToString().TrimEnd('\r');
        }
        return null;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try
        {
            _listenTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (Exception)
        {
            // 已经结束。
        }
        _cts?.Dispose();
        _cts = null;
        _listenTask = null;
        if (_ownsMutex)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch (Exception)
            {
                // 线程不对 / 已经释放。
            }
        }
        _mutex?.Dispose();
        _mutex = null;
        _ownsMutex = false;
    }
}
