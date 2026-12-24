namespace Kanjo.Core;

/// <summary>
/// 一个正在运行的目录监听器（Mac 的 <c>LogWatcher</c>，Windows 上是 <see cref="FileSystemWatcher"/>）。
/// 只负责「有变化就叫一下」，防抖 / 最小间隔全部交给 <see cref="RefreshScheduler"/>。
/// </summary>
public interface ILogWatcher : IDisposable
{
    /// <summary>实际在监听的目录（不存在的目录已经被滤掉）。</summary>
    IReadOnlyList<string> Paths { get; }

    bool IsActive { get; }
}

/// <summary>按目录列表创建监听器；目录都不存在时返回 null（Mac 的 <c>LogWatcher.start</c> 同样直接返回）。</summary>
public interface ILogWatcherFactory
{
    ILogWatcher? Start(IReadOnlyList<string> paths, Action onEvent);
}

/// <summary>
/// Windows 的日志监听：每个存在的目录一个递归 <see cref="FileSystemWatcher"/>，
/// 只关心写入 / 新建 / 改名 / 删除；任何一个目录报了变化就调用一次回调。
/// 出错（缓冲区溢出）时叫一次回调并换一个新的 watcher；目录被删时叫一次回调，
/// 然后每隔 <see cref="RecoveryInterval"/> 看一眼它有没有回来（只看 <c>Directory.Exists</c>，很便宜），
/// 回来了就重新监听并再叫一次回调，不用等兜底定时器。
/// </summary>
public sealed class FileSystemLogWatcherFactory : ILogWatcherFactory
{
    /// <summary>把变化事件合并到这个间隔里再上报，避免一次写日志触发几十次回调（FSEvents 也是合并的）。</summary>
    public TimeSpan Coalesce { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>目录丢失后，多久检查一次它有没有被重新建出来。</summary>
    public TimeSpan RecoveryInterval { get; init; } = TimeSpan.FromSeconds(10);

    public ILogWatcher? Start(IReadOnlyList<string> paths, Action onEvent)
    {
        var existing = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(SafeFullPath)
            .Where(p => p is not null && Directory.Exists(p))
            .Select(p => p!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (existing.Count == 0) return null;
        return new FileSystemLogWatcher(existing, onEvent, Coalesce, RecoveryInterval);
    }

    private static string? SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(DefaultPaths.ExpandTilde(path));
        }
        catch (Exception)
        {
            return null;
        }
    }
}

internal sealed class FileSystemLogWatcher : ILogWatcher
{
    private const NotifyFilters Filters = NotifyFilters.LastWrite | NotifyFilters.FileName |
                                          NotifyFilters.DirectoryName | NotifyFilters.Size |
                                          NotifyFilters.CreationTime;

    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>目录被删了、还没回来的路径。</summary>
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action _onEvent;
    private readonly object _lock = new();
    private readonly TimeSpan _coalesce;
    private readonly TimeSpan _recoveryInterval;
    private Timer? _coalesceTimer;
    private Timer? _recoveryTimer;
    private bool _disposed;

    public FileSystemLogWatcher(IReadOnlyList<string> paths, Action onEvent, TimeSpan coalesce, TimeSpan recoveryInterval)
    {
        Paths = paths;
        _onEvent = onEvent;
        _coalesce = coalesce;
        _recoveryInterval = recoveryInterval;
        foreach (var path in paths)
        {
            // 没有权限 / 目录刚好消失：跳过这个目录，别的照常。
            TryCreate(path);
        }
    }

    public IReadOnlyList<string> Paths { get; }

    public bool IsActive
    {
        get { lock (_lock) return !_disposed && _watchers.Count > 0; }
    }

    /// <summary>建一个目录的 watcher 并登记；失败返回 false。</summary>
    private bool TryCreate(string path)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            var w = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = Filters,
                InternalBufferSize = 64 * 1024,
            };
            watcher = w;
            w.Changed += (_, _) => OnEvent(path, w);
            w.Created += (_, _) => OnEvent(path, w);
            w.Deleted += (_, _) => OnEvent(path, w);
            w.Renamed += (_, _) => OnEvent(path, w);
            w.Error += (_, e) => OnError(path, w, e.GetException());
            var registered = false;
            lock (_lock)
            {
                if (!_disposed)
                {
                    _watchers[path] = w;
                    _missing.Remove(path);
                    registered = true;
                }
            }
            if (!registered)
            {
                DisposeWatcher(w);
                return false;
            }
            w.EnableRaisingEvents = true;
            return true;
        }
        catch (Exception)
        {
            if (watcher is not null)
            {
                Detach(path, watcher);
                DisposeWatcher(watcher);
            }
            return false;
        }
    }

    private void OnEvent(string path, FileSystemWatcher sender)
    {
        if (!IsCurrent(path, sender)) return;
        // 整个目录没了（被删）：这个 watcher 已经没用，转成「等它回来」。
        if (!Directory.Exists(path))
        {
            Lost(path, sender);
            return;
        }
        Trigger();
    }

    private void OnError(string path, FileSystemWatcher sender, Exception ex)
    {
        if (!IsCurrent(path, sender)) return;
        if (!Directory.Exists(path))
        {
            Lost(path, sender);
            return;
        }
        // 缓冲区溢出等：这个目录的 watcher 已经不可靠，换一个新的，并叫一次刷新把漏掉的变化补上。
        if (Detach(path, sender)) DisposeWatcher(sender);
        if (!TryCreate(path)) MarkMissing(path);
        Trigger();
    }

    /// <summary>目录被删：停掉这个 watcher，记为丢失，叫一次刷新（它会在目录回来后被重建）。</summary>
    private void Lost(string path, FileSystemWatcher sender)
    {
        if (!Detach(path, sender)) return;
        DisposeWatcher(sender);
        MarkMissing(path);
        Trigger();
    }

    private void MarkMissing(string path)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _missing.Add(path);
            _recoveryTimer ??= new Timer(_ => RecoverMissing(), null, _recoveryInterval, _recoveryInterval);
        }
    }

    /// <summary>目录丢失期间的定时检查：回来了就重建监听并叫一次刷新；全部回来后停表。</summary>
    private void RecoverMissing()
    {
        List<string> candidates;
        lock (_lock)
        {
            if (_disposed) return;
            candidates = [.. _missing];
        }
        var restored = false;
        foreach (var path in candidates)
        {
            if (Directory.Exists(path) && TryCreate(path)) restored = true;
        }
        lock (_lock)
        {
            if (_disposed) return;
            if (_missing.Count == 0 && _recoveryTimer is { } timer)
            {
                _recoveryTimer = null;
                timer.Dispose();
            }
        }
        if (restored) Trigger();
    }

    private bool IsCurrent(string path, FileSystemWatcher sender)
    {
        lock (_lock)
        {
            return !_disposed && _watchers.TryGetValue(path, out var current) && ReferenceEquals(current, sender);
        }
    }

    /// <summary>从登记表里摘掉这个 watcher（只有它还是当前的那个才摘）。</summary>
    private bool Detach(string path, FileSystemWatcher sender)
    {
        lock (_lock)
        {
            if (!_watchers.TryGetValue(path, out var current) || !ReferenceEquals(current, sender)) return false;
            _watchers.Remove(path);
            return true;
        }
    }

    private void Trigger()
    {
        lock (_lock)
        {
            if (_disposed) return;
            // 窗口从第一个事件起算，不随后续事件顺延：日志持续写入时也一定会上报。
            _coalesceTimer ??= new Timer(_ => Flush(), null, _coalesce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        lock (_lock)
        {
            _coalesceTimer?.Dispose();
            _coalesceTimer = null;
            if (_disposed) return;
        }
        _onEvent();
    }

    private static void DisposeWatcher(FileSystemWatcher watcher)
    {
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        catch (Exception)
        {
            // 已经释放。
        }
    }

    public void Dispose()
    {
        List<FileSystemWatcher> watchers;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _coalesceTimer?.Dispose();
            _coalesceTimer = null;
            _recoveryTimer?.Dispose();
            _recoveryTimer = null;
            watchers = [.. _watchers.Values];
            _watchers.Clear();
        }
        foreach (var watcher in watchers) DisposeWatcher(watcher);
    }
}
